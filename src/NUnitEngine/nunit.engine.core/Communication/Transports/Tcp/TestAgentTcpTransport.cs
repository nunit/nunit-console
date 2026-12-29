// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using NUnit.Common;
using NUnit.Engine.Agents;
using NUnit.Engine.Internal;
using NUnit.Engine.Communication.Messages;
using NUnit.Engine.Communication.Protocols;
using System.Xml.Serialization;
using System.IO;

namespace NUnit.Engine.Communication.Transports.Tcp
{
    /// <summary>
    /// TestAgentTcpTransport uses TCP to support
    /// a TestAgent in communicating with a TestAgency and
    /// with the runners that make use of it.
    /// </summary>
    public class TestAgentTcpTransport : ITestAgentTransport, ITestEventListener
    {
        private static readonly Logger log = InternalTrace.GetLogger(typeof(TestAgentTcpTransport));

        private string _agencyUrl;
        private Socket _clientSocket;
        private ITestEngineRunner _runner;
        private volatile bool _isRunning;
        private volatile bool _testsHaveStarted;
        private bool _stopIsPending;
        private bool _forceIsPending;
        private readonly object _runLock = new object();
        private readonly object _sendLock = new object();
        private readonly BinarySerializationProtocol _sendProtocol = new BinarySerializationProtocol();
        private XmlSerializer _testPackageSerializer = new XmlSerializer(typeof(TestPackage));

        public TestAgentTcpTransport(RemoteTestAgent agent, string serverUrl)
        {
            Guard.ArgumentNotNull(agent, nameof(agent));
            Agent = agent;

            Guard.ArgumentNotNullOrEmpty(serverUrl, nameof(serverUrl));
            _agencyUrl = serverUrl;

            var parts = serverUrl.Split(new char[] { ':' });
            Guard.ArgumentValid(parts.Length == 2, "Invalid server address specified. Must be a valid endpoint including the port number", nameof(serverUrl));
            ServerEndPoint = new IPEndPoint(IPAddress.Parse(parts[0]), int.Parse(parts[1]));
        }

        public TestAgent Agent { get; }

        public IPEndPoint ServerEndPoint { get; }

        // Internal to allow tests to use a smaller value
        internal int MaxMessageLength
        {
            set { _sendProtocol.MaxMessageLength = value; }
        }

        public bool Start()
        {
            log.Info("Connecting to TestAgency at {0}", _agencyUrl);

            // Connect to the server
            _clientSocket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            _clientSocket.Connect(ServerEndPoint);

            // Immediately upon connection send the agent Id as a raw byte array
            _clientSocket.Send(Agent.Id.ToByteArray());

            // Start the loop that reads and executes commands
            Thread commandLoop = new Thread(CommandLoop);
            commandLoop.Start();

            return true;
        }

        public void Stop()
        {
            Agent.StopSignal.Set();
            _clientSocket?.Close();
        }

        public ITestEngineRunner CreateRunner(TestPackage package)
        {
            return Agent.CreateRunner(package);
        }

        private void CommandLoop()
        {
            var socketReader = new SocketReader(_clientSocket, new BinarySerializationProtocol());

            try
            {
                while (true)
                {
                    var command = socketReader.GetNextMessage();

                    if (command.Code == MessageCode.StopAgent)
                        break;

                    // The runner can only be stopped while it's running tests
                    if (_isRunning && command.Code != MessageCode.RequestStopCommand && command.Code != MessageCode.ForcedStopCommand)
                    {
                        log.Error($"Stopping because {command.Code} was received while running tests");
                        break;
                    }

                    ExecuteCommand(command);
                }
            }
            catch (Exception ex)
            {
                // Without a connection, there's nothing more for the agent to do
                if (!Agent.WaitForStop(0))
                    log.Error("Lost the connection to the engine. {0}", ExceptionHelper.BuildMessageAndStackTrace(ex));
            }
            finally
            {
                Stop();
            }
        }

        private void ExecuteCommand(TestEngineMessage command)
        {
            switch (command.Code)
            {
                case MessageCode.CreateRunner:
                    SendResultOf(() =>
                    {
                        _runner = CreateRunner(new TestPackage().FromXml(command.Data));
                        return null;
                    });
                    break;

                case MessageCode.LoadCommand:
                    SendResultOf(() => _runner.Load().Xml.OuterXml);
                    break;

                case MessageCode.ReloadCommand:
                    SendResultOf(() => _runner.Reload().Xml.OuterXml);
                    break;

                case MessageCode.UnloadCommand:
                    SendResultOf(() =>
                    {
                        _runner.Unload();
                        return null;
                    });
                    break;

                case MessageCode.ExploreCommand:
                    SendResultOf(() => _runner.Explore(new TestFilter(command.Data)).Xml.OuterXml);
                    break;

                case MessageCode.CountCasesCommand:
                    SendResultOf(() => _runner.CountTestCases(new TestFilter(command.Data)).ToString());
                    break;

                case MessageCode.RunCommand:
                    StartRun(new TestFilter(command.Data));
                    break;

                case MessageCode.RunAsyncCommand:
                    _runner.RunAsync(this, new TestFilter(command.Data));
                    break;

                case MessageCode.RequestStopCommand:
                    StopRun(force: false);
                    break;

                case MessageCode.ForcedStopCommand:
                    StopRun(force: true);
                    break;
            }
        }

        /// <summary>
        /// Run the tests on a separate thread, so that requests to stop can be received.
        /// </summary>
        private void StartRun(TestFilter filter)
        {
            lock (_runLock)
            {
                _isRunning = true;
                _testsHaveStarted = false;
                _stopIsPending = _forceIsPending = false;
            }

            var runThread = new Thread(() =>
            {
                try
                {
                    SendResultOf(() =>
                    {
                        try
                        {
                            return _runner.Run(this, filter).Xml.OuterXml;
                        }
                        finally
                        {
                            // The engine may send another command as soon as it has the result
                            lock (_runLock)
                                _isRunning = false;
                        }
                    });
                }
                catch (Exception ex)
                {
                    log.Error("Unable to send the result of the run. {0}", ExceptionHelper.BuildMessageAndStackTrace(ex));
                    Stop();
                }
            })
            {
                Name = "RunThread",
                IsBackground = true
            };
            runThread.Start();
        }

        private void StopRun(bool force)
        {
            lock (_runLock)
            {
                // If the run has already finished, there's nothing to stop
                if (!_isRunning)
                    return;

                // The runner may still be loading the tests, so wait for the first event
                if (!_testsHaveStarted)
                {
                    _stopIsPending = true;
                    _forceIsPending |= force;
                    return;
                }
            }

            try
            {
                if (force)
                    _runner.ForcedStop();
                else
                    _runner.RequestStop();
            }
            catch (Exception ex)
            {
                // The engine doesn't wait for a reply
                log.Error("Failed to stop the run. {0}", ExceptionHelper.BuildMessageAndStackTrace(ex));
            }
        }

        /// <summary>
        /// Send the result of a command or, if it throws, the error.
        /// </summary>
        private void SendResultOf(Func<string> command)
        {
            byte[] reply;

            try
            {
                // Encoding fails if the result is too big, so it's included here
                reply = _sendProtocol.Encode(new TestEngineMessage(MessageCode.CommandResult, command()));
            }
            catch (Exception ex)
            {
                log.Error("Command failed. {0}", ExceptionHelper.BuildMessageAndStackTrace(ex));
                reply = _sendProtocol.Encode(new TestEngineMessage(MessageCode.CommandError,
                    ExceptionHelper.BuildMessage(ex) + Environment.NewLine + ExceptionHelper.BuildMessageAndStackTrace(ex)));
            }

            Send(reply);
        }

        public void OnTestEvent(string report)
        {
            Send(_sendProtocol.Encode(new TestEngineMessage(MessageCode.ProgressReport, report)));

            if (!_testsHaveStarted)
                OnTestsStarted();
        }

        private void OnTestsStarted()
        {
            lock (_runLock)
            {
                if (_testsHaveStarted)
                    return;

                _testsHaveStarted = true;
                if (!_stopIsPending)
                    return;
            }

            // The framework is waiting for us to handle the event, so don't stop it on this thread
            bool force = _forceIsPending;
            ThreadPool.QueueUserWorkItem(_ => StopRun(force));
        }

        private void Send(byte[] bytes)
        {
            // Tests running in parallel may report events at the same time
            lock (_sendLock)
            {
                int sent = 0;
                while (sent < bytes.Length)
                    sent += _clientSocket.Send(bytes, sent, bytes.Length - sent, SocketFlags.None);
            }
        }
    }
}
