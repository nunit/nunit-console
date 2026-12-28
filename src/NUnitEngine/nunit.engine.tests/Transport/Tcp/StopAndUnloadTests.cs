// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using NSubstitute;
using NUnit.Engine.Agents;
using NUnit.Engine.Extensibility;
using NUnit.Engine.Runners;
using NUnit.Engine.Services;
using NUnit.Engine.Services.Tests.Fakes;
using NUnit.Framework;

namespace NUnit.Engine.Communication.Transports.Tcp
{
    /// <summary>
    /// Tests stopping and unloading while an agent that uses TCP is running tests.
    /// The agent is in this process, but it's connected to the engine by TCP.
    /// </summary>
    public class StopAndUnloadTests
    {
        private const int TIMEOUT = 10000;

        private TcpServer _server;
        private TestAgentTcpProxy _proxy;
        private InProcessAgent _agent;

        [TearDown]
        public void TearDown()
        {
            _server?.Stop();
            _agent?.Dispose();
            _server = null;
            _agent = null;
        }

        [Test]
        public void StopWhileLoadingDoesNotLoadAgain()
        {
            int loadCount = 0;
            var isLoading = new ManualResetEvent(false);

            var driver = Substitute.For<IFrameworkDriver>();
            driver.Load(null, null).ReturnsForAnyArgs(_ =>
            {
                Interlocked.Increment(ref loadCount);
                isLoading.Set();
                Thread.Sleep(500);
                return "<test-suite />";
            });
            driver.Run(null, null).ReturnsForAnyArgs(_ =>
            {
                Thread.Sleep(1000);
                return "<test-suite />";
            });

            var driverService = Substitute.For<IDriverService>();
            driverService.GetDriver(null, null, null, false).ReturnsForAnyArgs(driver);
            var services = Substitute.For<IServiceLocator>();
            services.GetService<IDriverService>().Returns(driverService);

            StartAgent(new LocalTestRunner(services, new TestPackage(new[] { "test.dll" })));

            // The package hasn't been loaded, so this loads it first
            var run = Task.Run(() => _proxy.Run(Substitute.For<ITestEventListener>(), TestFilter.Empty));
            Assert.That(isLoading.WaitOne(TIMEOUT), "The package is not being loaded");

            _proxy.RequestStop();

            Assert.That(Task.WaitAny(new Task[] { run }, TIMEOUT), Is.EqualTo(0), "The run did not finish");
            Assert.Multiple(() =>
            {
                Assert.That(run.Exception?.InnerException, Is.Null, "The run failed");
                Assert.That(loadCount, Is.EqualTo(1), "Number of times the package was loaded");
            });
        }

        [Test]
        public void UnloadAtTheEndOfARunDoesNotAffectTheNextCommand()
        {
            var runner = new FakeRunner { SendEvent = true, UnloadTime = 300 };
            StartAgent(runner);

            // The agent finishes the run while the engine is still handling an event
            var eventReceived = new ManualResetEvent(false);
            var finishEvent = new ManualResetEvent(false);
            var listener = Substitute.For<ITestEventListener>();
            listener.When(l => l.OnTestEvent(Arg.Any<string>())).Do(_ =>
            {
                eventReceived.Set();
                finishEvent.WaitOne(TIMEOUT);
            });

            var run = Task.Run(() => _proxy.Run(listener, TestFilter.Empty));
            Assert.That(eventReceived.WaitOne(TIMEOUT), "The event was not received");
            Assert.That(runner.RunFinished.WaitOne(TIMEOUT), "The run did not finish");
            Thread.Sleep(200); // Allow the agent to send the result

            var unload = Task.Run(() => _proxy.Unload());
            Assert.That(runner.UnloadStarted.WaitOne(TIMEOUT), "The agent did not unload");
            finishEvent.Set();

            Assert.That(Task.WaitAll(new Task[] { run, unload }, TIMEOUT), "The engine is still waiting for the agent");
            Assert.That(run.Result.Xml.Name, Is.EqualTo("run"));
            Assert.That(_proxy.CountTestCases(TestFilter.Empty), Is.EqualTo(FakeRunner.TEST_COUNT));
        }

        private void StartAgent(ITestEngineRunner runner)
        {
            var connected = new ManualResetEvent(false);
            _server = new TcpServer();
            _server.ClientConnected += (socket, id) =>
            {
                _proxy = new TestAgentTcpProxy(socket, id);
                connected.Set();
            };
            _server.Start();

            _agent = new InProcessAgent(Guid.NewGuid(), _server.EndPoint.ToString(), runner);
            _agent.Start();
            Assert.That(connected.WaitOne(TIMEOUT), "The agent did not connect");

            _proxy.CreateRunner(new TestPackage("test.dll"));
        }

#if NETFRAMEWORK
        [Test]
        public void ProcessRunnerPassesOnTheKindOfStop([Values] bool force)
        {
            var fakeRunner = new FakeRunner { RunUntilStopped = true };

            WithProcessRunner(fakeRunner, processRunner =>
            {
                var run = Task.Run(() => processRunner.Run(Substitute.For<ITestEventListener>(), TestFilter.Empty));
                Assert.That(fakeRunner.RunStarted.WaitOne(TIMEOUT), "The run did not start");

                if (force)
                    processRunner.ForcedStop();
                else
                    processRunner.RequestStop();

                Assert.That(run.Wait(TIMEOUT), "The run was not stopped");
                Assert.That(fakeRunner.WasForced, Is.EqualTo(force));
            });
        }

        [Test]
        public void ProcessRunnerCanLoadAgainAfterUnloadDuringARun()
        {
            // Nothing stops this run, as when a framework ignores the request
            var fakeRunner = new FakeRunner { RunUntilStopped = true };

            WithProcessRunner(fakeRunner, processRunner =>
            {
                processRunner.Load();
                var run = Task.Run(() => processRunner.Run(Substitute.For<ITestEventListener>(), TestFilter.Empty));
                Assert.That(fakeRunner.RunStarted.WaitOne(TIMEOUT), "The run did not start");

                processRunner.Unload();
                Assert.That(run.Wait(TIMEOUT), "The engine is still waiting for the run");

                Assert.That(processRunner.Load().Xml.Name, Is.EqualTo("load"));
            });
        }

        private static void WithProcessRunner(FakeRunner fakeRunner, Action<ProcessRunner> test)
        {
            var package = new TestPackage("test.dll");
            package.Settings[EnginePackageSettings.TargetRuntimeFramework] = "netcore-8.0";

            var agency = new InProcessTestAgency(fakeRunner);
            var services = new ServiceContext();
            services.Add(new FakeRuntimeService());
            services.Add(agency);
            services.ServiceManager.StartServices();

            try
            {
                using (var processRunner = new ProcessRunner(services, package))
                    test(processRunner);
            }
            finally
            {
                fakeRunner.StopRequested.Set();
                agency.CleanUp();
                services.ServiceManager.Dispose();
            }
        }

        /// <summary>
        /// Starts agents in this process. An idle process stands in for each agent process.
        /// </summary>
        private sealed class InProcessTestAgency : TestAgency
        {
            private readonly ITestEngineRunner _runner;
            private readonly List<Process> _processes = new List<Process>();
            private readonly HashSet<Process> _endedProcesses = new HashSet<Process>();

            public InProcessTestAgency(ITestEngineRunner runner)
            {
                _runner = runner;
            }

            internal override Process CreateAgentProcess(TestPackage package, Guid agentId)
            {
                // This waits for input and ends normally when the input is closed
                var process = new Process
                {
                    StartInfo = new ProcessStartInfo
                    {
                        FileName = Path.DirectorySeparatorChar == '\\' ? Path.Combine(Environment.SystemDirectory, "sort.exe") : "cat",
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardInput = true
                    },
                    EnableRaisingEvents = true
                };
                _processes.Add(process);

                Task.Run(() =>
                {
                    Thread.Sleep(500); // The agency has to know about the agent before it connects

                    var agent = new InProcessAgent(agentId, TcpEndPoint, _runner);
                    agent.Start();
                    agent.WaitForStop(Timeout.Infinite);
                    EndProcess(process);
                });

                return process;
            }

            public void CleanUp()
            {
                foreach (var process in _processes)
                {
                    EndProcess(process);
                    process.WaitForExit(TIMEOUT);
                }
            }

            private void EndProcess(Process process)
            {
                // The input can only be closed once, by the agent or when cleaning up
                lock (_endedProcesses)
                    if (_endedProcesses.Add(process))
                        process.StandardInput.Close();
            }
        }
#endif

        private sealed class InProcessAgent : RemoteTestAgent
        {
            private readonly ITestEngineRunner _runner;

            public InProcessAgent(Guid id, string serverUrl, ITestEngineRunner runner) : base(null, id)
            {
                _runner = runner;
                Transport = new TestAgentTcpTransport(this, serverUrl);
            }

            public override ITestEngineRunner CreateRunner(TestPackage package) => _runner;
        }

        private sealed class FakeRunner : ITestEngineRunner
        {
            public const int TEST_COUNT = 5;

            public bool SendEvent { get; set; }

            public bool RunUntilStopped { get; set; }

            public int UnloadTime { get; set; }

            public bool WasForced { get; private set; }

            public ManualResetEvent RunStarted { get; } = new ManualResetEvent(false);

            public ManualResetEvent RunFinished { get; } = new ManualResetEvent(false);

            public ManualResetEvent StopRequested { get; } = new ManualResetEvent(false);

            public ManualResetEvent UnloadStarted { get; } = new ManualResetEvent(false);

            public TestEngineResult Load() => new TestEngineResult("<load />");

            public TestEngineResult Reload() => new TestEngineResult("<reload />");

            public TestEngineResult Explore(TestFilter filter) => new TestEngineResult("<explore />");

            public int CountTestCases(TestFilter filter) => TEST_COUNT;

            public TestEngineResult Run(ITestEventListener listener, TestFilter filter)
            {
                RunStarted.Set();
                if (SendEvent)
                    listener.OnTestEvent("<event />");
                if (RunUntilStopped)
                    StopRequested.WaitOne();
                RunFinished.Set();

                return new TestEngineResult("<run />");
            }

            public AsyncTestEngineResult RunAsync(ITestEventListener listener, TestFilter filter) => throw new NotImplementedException();

            public void Unload()
            {
                UnloadStarted.Set();
                Thread.Sleep(UnloadTime);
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
        }
    }
}
