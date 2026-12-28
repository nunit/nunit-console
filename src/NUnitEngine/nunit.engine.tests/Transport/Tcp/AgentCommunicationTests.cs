// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Engine.Agents;
using NUnit.Framework;

namespace NUnit.Engine.Communication.Transports.Tcp
{
    /// <summary>
    /// Tests the engine and agent ends of the TCP transport together. Only the
    /// runner used by the agent is a fake, so that it can misbehave as needed.
    /// </summary>
    public class AgentCommunicationTests
    {
        private const int TIMEOUT = 5000;

        private TcpServer _server;
        private TestAgentTcpProxy _proxy;
        private Socket _engineSocket;
        private ManualResetEvent _connected;
        private FakeAgent _agent;
        private FakeRunner _runner;

        [SetUp]
        public void SetUp()
        {
            _connected = new ManualResetEvent(false);
            _server = new TcpServer();
            _server.ClientConnected += (socket, id) =>
            {
                _engineSocket = socket;
                _proxy = new TestAgentTcpProxy(socket, id);
                _connected.Set();
            };
            _server.Start();

            _runner = new FakeRunner();
            _agent = new FakeAgent(_runner);
        }

        [TearDown]
        public void TearDown()
        {
            _runner.TestsMayStart.Set();
            _runner.StopRequested.Set();
            _server.Stop();
            _engineSocket?.Close();
            _agent.Dispose();
            _connected.Dispose();
        }

        [Test]
        public void PackageSettingsKeepTheirValues()
        {
            var parameters = new Dictionary<string, string> { { "x", "1;2" }, { "y", "z" } };
            var package = new TestPackage("test.dll");
            package.AddSetting("Flag", true);
            package.AddSetting("Number", 42);
            package.AddSetting("Text", "True");
            package.AddSetting("TestParametersDictionary", parameters);

            StartAgent();
            InTime(() => _proxy.CreateRunner(package).Load());

            var settings = _agent.Package.Settings;
            Assert.Multiple(() =>
            {
                Assert.That(settings["Flag"], Is.EqualTo(true));
                Assert.That(settings["Number"], Is.EqualTo(42));
                Assert.That(settings["Text"], Is.EqualTo("True"));
                Assert.That(settings["TestParametersDictionary"], Is.EqualTo(parameters));
            });
        }

        [Test]
        public void ErrorIsReported([Values("Load", "Reload", "Explore", "CountTestCases", "Run", "Unload")] string command)
        {
            CreateRunner();
            _runner.FailingCommand = command;

            Assert.That(() => InTime(() => Execute(command)),
                Throws.TypeOf<NUnitEngineException>().With.Message.Contains($"{command} went wrong"));

            // The agent can still be used
            _runner.FailingCommand = null;
            Assert.That(InTime(() => _proxy.CountTestCases(TestFilter.Empty)), Is.EqualTo(FakeRunner.TEST_COUNT));
        }

        [Test]
        public void ErrorCreatingRunnerIsReported()
        {
            _agent.FailToCreateRunner = true;
            StartAgent();

            Assert.That(() => InTime(() => _proxy.CreateRunner(new TestPackage("test.dll"))),
                Throws.TypeOf<NUnitEngineException>().With.Message.Contains("CreateRunner went wrong"));
        }

        [Test]
        public void UnloadIsCompleteWhenItReturns()
        {
            CreateRunner();
            _runner.UnloadTime = 300;

            InTime(() => _proxy.Unload());

            Assert.That(_runner.IsUnloaded);
        }

        [Test]
        public void RunMayBeStopped([Values] bool force)
        {
            CreateRunner();
            _runner.RunUntilStopped = true;

            var run = Task.Run(() => _proxy.Run(new EventCollector(), TestFilter.Empty));
            Assert.That(_runner.RunStarted.WaitOne(TIMEOUT), "The run did not start");

            if (force)
                _proxy.ForcedStop();
            else
                _proxy.RequestStop();

            Assert.That(run.Wait(TIMEOUT), "The run was not stopped");
            Assert.That(_runner.WasForced, Is.EqualTo(force));
            Assert.That(InTime(() => _proxy.CountTestCases(TestFilter.Empty)), Is.EqualTo(FakeRunner.TEST_COUNT));
        }

        [Test]
        public void StopIsHeldUntilTestsHaveStarted([Values] bool force)
        {
            CreateRunner();
            _runner.TestsMayStart.Reset();
            _runner.RunUntilStopped = true;

            var run = Task.Run(() => _proxy.Run(new EventCollector(), TestFilter.Empty));
            Assert.That(_runner.RunStarted.WaitOne(TIMEOUT), "The run did not start");

            if (force)
                _proxy.ForcedStop();
            else
                _proxy.RequestStop();

            // The runner may still be loading the tests, so it can't be stopped yet
            Assert.That(_runner.StopRequested.WaitOne(500), Is.False, "The runner was stopped too early");

            _runner.TestsMayStart.Set();
            Assert.That(run.Wait(TIMEOUT), "The run was not stopped");
            Assert.That(_runner.WasForced, Is.EqualTo(force));
        }

        [Test]
        public void EventsMayBeSentAtTheSameTime()
        {
            CreateRunner();
            _runner.Events = Enumerable.Range(0, 400).Select(n => $"<event n='{n}'>{new string('x', 50000)}</event>").ToArray();
            var listener = new EventCollector();

            InTime(() => _proxy.Run(listener, TestFilter.Empty));

            var events = listener.Events.Skip(1).ToArray(); // The first is the start event
            Assert.That(events.Length, Is.EqualTo(_runner.Events.Length));
            Assert.That(new HashSet<string>(events).SetEquals(_runner.Events), "Some events were damaged");
        }

        [Test]
        public void EngineNoticesThatAgentHasDisconnected()
        {
            using (var client = new TcpClient())
            {
                client.Connect(_server.EndPoint);
                client.Client.Send(Guid.NewGuid().ToByteArray());
                Assert.That(_connected.WaitOne(TIMEOUT), "The agent did not connect");
                client.Client.Shutdown(SocketShutdown.Send);

                Assert.That(() => InTime(() => _proxy.Load()), Throws.InstanceOf<IOException>());
            }
        }

        [Test]
        public void StoppingAnAgentThatHasDiedIsNotAnError()
        {
            var client = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            client.Connect(_server.EndPoint);
            client.Send(Guid.NewGuid().ToByteArray());
            Assert.That(_connected.WaitOne(TIMEOUT), "The agent did not connect");

            // Reset the connection, as happens when a process dies
            client.LingerState = new LingerOption(true, 0);
            client.Close();

            Assert.That(() => _engineSocket.Poll(TIMEOUT * 1000, SelectMode.SelectRead), "The connection is still open");
            Assert.That(() => _proxy.Stop(), Throws.Nothing);
        }

        [Test]
        public void AgentStopsWhenEngineDisconnects()
        {
            CreateRunner();

            _engineSocket.Shutdown(SocketShutdown.Both);
            _engineSocket.Close();

            Assert.That(_agent.WaitForStop(TIMEOUT), "The agent is still waiting for commands");
        }

        private void StartAgent()
        {
            _agent.Transport = new TestAgentTcpTransport(_agent, _server.EndPoint.ToString());
            _agent.Start();
            Assert.That(_connected.WaitOne(TIMEOUT), "The agent did not connect");
        }

        private void CreateRunner()
        {
            StartAgent();
            InTime(() => _proxy.CreateRunner(new TestPackage("test.dll")));
        }

        private void Execute(string command)
        {
            switch (command)
            {
                case "Load": _proxy.Load(); break;
                case "Reload": _proxy.Reload(); break;
                case "Explore": _proxy.Explore(TestFilter.Empty); break;
                case "CountTestCases": _proxy.CountTestCases(TestFilter.Empty); break;
                case "Run": _proxy.Run(new EventCollector(), TestFilter.Empty); break;
                case "Unload": _proxy.Unload(); break;
                default: throw new ArgumentException("Unknown command", nameof(command));
            }
        }

        private static void InTime(Action action)
        {
            InTime(() => { action(); return true; });
        }

        private static T InTime<T>(Func<T> function)
        {
            var task = Task.Run(function);

            // WaitAny doesn't throw if the task fails
            Assert.That(Task.WaitAny(new Task[] { task }, TIMEOUT), Is.EqualTo(0), "The engine is still waiting for the agent");

            // This throws the original exception
            return task.GetAwaiter().GetResult();
        }

        private class EventCollector : ITestEventListener
        {
            public List<string> Events { get; } = new List<string>();

            public void OnTestEvent(string report) => Events.Add(report);
        }

        private class FakeAgent : RemoteTestAgent
        {
            private readonly FakeRunner _runner;

            public FakeAgent(FakeRunner runner) : base(null, Guid.NewGuid())
            {
                _runner = runner;
            }

            public bool FailToCreateRunner { get; set; }

            public TestPackage Package { get; private set; }

            public override ITestEngineRunner CreateRunner(TestPackage package)
            {
                if (FailToCreateRunner)
                    throw new InvalidOperationException("CreateRunner went wrong");

                Package = package;
                return _runner;
            }

            protected override void Dispose(bool disposing)
            {
                if (Transport != null)
                    base.Dispose(disposing);
            }
        }

        private class FakeRunner : ITestEngineRunner
        {
            public const int TEST_COUNT = 5;
            public const string START_EVENT = "<start-suite />";

            public string FailingCommand { get; set; }

            public string[] Events { get; set; } = new string[0];

            public bool RunUntilStopped { get; set; }

            public ManualResetEvent RunStarted { get; } = new ManualResetEvent(false);

            /// <summary>Not set while the runner is still loading the tests.</summary>
            public ManualResetEvent TestsMayStart { get; } = new ManualResetEvent(true);

            public ManualResetEvent StopRequested { get; } = new ManualResetEvent(false);

            public bool WasForced { get; private set; }

            public int UnloadTime { get; set; }

            public bool IsUnloaded { get; private set; }

            public TestEngineResult Load() => Result("Load");

            public TestEngineResult Reload() => Result("Reload");

            public TestEngineResult Explore(TestFilter filter) => Result("Explore");

            public int CountTestCases(TestFilter filter)
            {
                Result("CountTestCases");
                return TEST_COUNT;
            }

            public TestEngineResult Run(ITestEventListener listener, TestFilter filter)
            {
                RunStarted.Set();
                TestsMayStart.WaitOne();
                listener.OnTestEvent(START_EVENT);

                if (RunUntilStopped)
                    StopRequested.WaitOne();

                Parallel.ForEach(Events, listener.OnTestEvent);

                return Result("Run");
            }

            public AsyncTestEngineResult RunAsync(ITestEventListener listener, TestFilter filter)
            {
                throw new NotImplementedException();
            }

            public void Unload()
            {
                Thread.Sleep(UnloadTime);
                Result("Unload");
                IsUnloaded = true;
            }

            public void RequestStop() => StopRequested.Set();

            public void ForcedStop()
            {
                WasForced = true;
                StopRequested.Set();
            }

            public void Dispose()
            {
            }

            private TestEngineResult Result(string command)
            {
                if (command == FailingCommand)
                    throw new InvalidOperationException($"{command} went wrong");

                return new TestEngineResult($"<{command} />");
            }
        }
    }
}
