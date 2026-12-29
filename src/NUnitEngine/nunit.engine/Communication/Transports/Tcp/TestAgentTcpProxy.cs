// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System;
using System.Net.Sockets;
using NUnit.Engine.Runners;
using NUnit.Engine.Communication.Messages;
using NUnit.Engine.Communication.Protocols;
using NUnit.Engine.Internal;

namespace NUnit.Engine.Communication.Transports.Tcp
{
    /// <summary>
    /// TestAgentTcpProxy wraps a RemoteTestAgent so that certain
    /// of its properties may be accessed directly.
    /// </summary>
    internal class TestAgentTcpProxy : ITestAgent, ITestEngineRunner
    {
        private Socket _socket;
        private volatile bool _isRunning;
        private readonly object _sendLock = new object();
        private BinarySerializationProtocol _wireProtocol = new BinarySerializationProtocol();

        public TestAgentTcpProxy(Socket socket, Guid id)
        {
           _socket = socket;
            Id = id;
        }

        public Guid Id { get; }

        /// <summary>
        /// True if the agent has been told to stop, so that it can't be used again.
        /// </summary>
        public bool IsStopped { get; private set; }

        public ITestEngineRunner CreateRunner(TestPackage package)
        {
            SendCommandMessage(MessageCode.CreateRunner, package.ToXml());
            CommandResult();

            // Agent also functions as the runner
            return this;
        }

        public bool Start()
        {
            SendCommandMessage(MessageCode.StartAgent);
            return bool.Parse(CommandResult());
        }

        public void Stop()
        {
            IsStopped = true;

            try
            {
                SendCommandMessage(MessageCode.StopAgent);
            }
            catch (SocketException)
            {
                // The agent has died or is stopping because it lost the connection
            }
        }

        public TestEngineResult Load()
        {
            SendCommandMessage(MessageCode.LoadCommand);
            return new TestEngineResult(CommandResult());
        }

        public void Unload()
        {
            // While we're waiting for the result of a run, we can't wait for another reply.
            // The agent may have just finished, so we can't rely on it to know that. We
            // tell it to stop, which it does without replying, whether or not it's running.
            if (_isRunning)
            {
                Stop();
                return;
            }

            SendCommandMessage(MessageCode.UnloadCommand);
            CommandResult();
        }

        public TestEngineResult Reload()
        {
            SendCommandMessage(MessageCode.ReloadCommand);
            return new TestEngineResult(CommandResult());
        }

        public int CountTestCases(TestFilter filter)
        {
            SendCommandMessage(MessageCode.CountCasesCommand, filter.Text);
            return int.Parse(CommandResult());
        }

        public TestEngineResult Run(ITestEventListener listener, TestFilter filter)
        {
            return RunWithStop(listener, filter, null, null);
        }

        /// <summary>
        /// Orders the final stop check and the run command against stop commands
        /// on the same connection. If a stop wins, no run command is sent.
        /// </summary>
        internal TestEngineResult RunWithStop(ITestEventListener listener, TestFilter filter,
            RunStopState stop, TestPackage package)
        {
            try
            {
                lock (_sendLock)
                {
                    if (stop?.IsRequested == true && package != null)
                        return RunStopState.Cancelled(package);

                    _isRunning = true;
                    SendCommandMessage(MessageCode.RunCommand, filter.Text);
                }

                return TestRunResult(listener);
            }
            finally
            {
                _isRunning = false;
            }
        }

        public AsyncTestEngineResult RunAsync(ITestEventListener listener, TestFilter filter)
        {
            SendCommandMessage(MessageCode.RunAsyncCommand, filter.Text);
            // TODO: Should we get the async result from the agent or just use our own?
            //return CommandResult<AsyncTestEngineResult>();
            return new AsyncTestEngineResult();
        }

        public void RequestStop() => SendCommandMessage(MessageCode.RequestStopCommand);

        public void ForcedStop() => SendCommandMessage(MessageCode.ForcedStopCommand);

        public TestEngineResult Explore(TestFilter filter)
        {
            SendCommandMessage(MessageCode.ExploreCommand, filter.Text);
            return new TestEngineResult(CommandResult());
        }

        public void Dispose()
        {
        }

        private void SendCommandMessage(string command, string data=null)
        {
            // A request to stop may come from another thread
            lock (_sendLock)
                _socket.Send(_wireProtocol.Encode(new TestEngineMessage(command, data)));
        }

        private string CommandResult()
        {
            var message = new SocketReader(_socket, _wireProtocol).GetNextMessage();
            ThrowIfError(message);
            return message.Data;
        }

        // Return the result of a test run as a TestEngineResult. ProgressMessages
        // preceding the final CommandReturnMessage are handled as well.
        private TestEngineResult TestRunResult(ITestEventListener listener)
        {
            var rdr = new SocketReader(_socket, _wireProtocol);
            while (true)
            {
                var receivedMessage = rdr.GetNextMessage();

                if (receivedMessage.Code == MessageCode.CommandResult)
                    return new TestEngineResult(receivedMessage.Data);

                if (receivedMessage.Code == MessageCode.ProgressReport)
                    listener.OnTestEvent(receivedMessage.Data);
                else
                {
                    ThrowIfError(receivedMessage);
                    throw new InvalidOperationException($"Expected either a ProgressMessage or a CommandReturnMessage but received a {receivedMessage.Code}");
                }
            }
        }

        private static void ThrowIfError(TestEngineMessage message)
        {
            if (message.Code == MessageCode.CommandError)
                throw new NUnitEngineException(message.Data);
        }
    }
}
