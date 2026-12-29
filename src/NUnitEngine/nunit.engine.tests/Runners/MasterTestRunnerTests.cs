// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using NUnit.Common;
using NUnit.Framework;
using NSubstitute;
using NUnit.Engine.Services;
using NUnit.Framework.Internal;
using NSubstitute.Core.Arguments;

namespace NUnit.Engine.Runners
{
    [TestFixtureSource(nameof(TestData))]
    public class MasterTestRunnerTests
    {
        private FakeServiceContext _services;
        private TestPackage _package;

        private ITestEngineRunner _engineRunner;
        private MasterTestRunner _masterTestRunner;

        private static TestFixtureData[] TestData =
        {
            new TestFixtureData(new[] { "test.dll" }),
            new TestFixtureData(new[] { "test1.dll", "test2.dll" })
        };

        public MasterTestRunnerTests(params string[] testFiles)
        {
            _package = new TestPackage(testFiles);
        }

        [SetUp]
        public void Initialize()
        {
            // Fake Context provides  substitutes for all services
            _services = new FakeServiceContext();
            _services.Initialize();

            _engineRunner = Substitute.For<ITestEngineRunner>();
            _services.TestRunnerFactory.MakeTestRunner(_package).ReturnsForAnyArgs(_engineRunner);

            _masterTestRunner = new MasterTestRunner(_services, _package);
        }

        [TearDown]
        public void Cleanup()
        {
            _engineRunner.Dispose();
            _masterTestRunner.Dispose();
        }

        //[Test]
        //public void Load()
        //{
        //    _engineRunner.Load().Returns(new TestEngineResult());
        //    _masterTestRunner.Load();
        //    _engineRunner.Received().Load();
        //}

        //[Test]
        //public void Reload()
        //{
        //    _engineRunner.Reload().Returns(new TestEngineResult());
        //    _masterTestRunner.Reload();
        //    _engineRunner.Received().Reload();
        //}

        [Test]
        public void Explore()
        {
            var filter = TestFilter.Empty;
            _engineRunner.Explore(filter).Returns(new TestEngineResult());
            _masterTestRunner.Explore(filter);
            _engineRunner.Received().Explore(filter);
        }

        [Test]
        public void Run()
        {
            var listener = Substitute.For<ITestEventListener>();
            var filter = TestFilter.Empty;
            _engineRunner.Run(Arg.Any<TestEventDispatcher>(), filter).Returns(new TestEngineResult());
            _masterTestRunner.Run(listener, filter);
            _engineRunner.Received().Run(Arg.Any<TestEventDispatcher>(), filter);
        }

        [Test]
        public void RunAsync()
        {
            var listener = Substitute.For<ITestEventListener>();
            var filter = TestFilter.Empty;
            _engineRunner.Run(Arg.Any<TestEventDispatcher>(), filter).Returns(new TestEngineResult());
            var testRun = _masterTestRunner.RunAsync(listener, filter);
            Assert.That(testRun.Wait(WAIT_TIMEOUT), "Run did not complete");
            _engineRunner.Received().Run(Arg.Any<TestEventDispatcher>(), filter);
        }

        // Outside a run there is no engine runner to stop. See StopCallsArePassedOnDuringRun.
        [Test]
        public void RequestStopWithoutRunIsIgnored()
        {
            Assert.That(() => _masterTestRunner.RequestStop(), Throws.Nothing);

            _services.TestRunnerFactory.DidNotReceiveWithAnyArgs().MakeTestRunner(default!);
        }

        private const int WAIT_TIMEOUT = 10000;

        private static readonly TestCaseData[] CallsNotAllowedDuringRun =
        {
            new TestCaseData(new Action<ITestRunner>(r => r.Load())).SetArgDisplayNames("Load"),
            new TestCaseData(new Action<ITestRunner>(r => r.Reload())).SetArgDisplayNames("Reload"),
            new TestCaseData(new Action<ITestRunner>(r => r.Unload())).SetArgDisplayNames("Unload"),
            new TestCaseData(new Action<ITestRunner>(r => r.Explore(TestFilter.Empty))).SetArgDisplayNames("Explore"),
            new TestCaseData(new Action<ITestRunner>(r => r.CountTestCases(TestFilter.Empty))).SetArgDisplayNames("CountTestCases"),
            new TestCaseData(new Action<ITestRunner>(r => r.Run(null, TestFilter.Empty))).SetArgDisplayNames("Run"),
            new TestCaseData(new Action<ITestRunner>(r => r.RunAsync(null, TestFilter.Empty))).SetArgDisplayNames("RunAsync"),
        };

        [TestCaseSource(nameof(CallsNotAllowedDuringRun))]
        public void CallsOtherThanStopThrowDuringRun(Action<ITestRunner> call)
        {
            using (var run = new BlockedRun(_engineRunner, _masterTestRunner))
            {
                Assert.That(() => call(_masterTestRunner), Throws.InvalidOperationException);
                _engineRunner.DidNotReceive().Load();
                _engineRunner.DidNotReceive().Reload();
                _engineRunner.DidNotReceive().Unload();
                _engineRunner.DidNotReceive().Explore(Arg.Any<TestFilter>());
                _engineRunner.Received(1).Run(Arg.Any<ITestEventListener>(), Arg.Any<TestFilter>());
            }
        }

        [Test]
        public void StopCallsArePassedOnDuringRun()
        {
            using (var run = new BlockedRun(_engineRunner, _masterTestRunner))
            {
                Assert.That(() => _masterTestRunner.RequestStop(), Throws.Nothing);
                Assert.That(() => _masterTestRunner.ForcedStop(), Throws.Nothing);
                _engineRunner.Received().RequestStop();
                _engineRunner.Received().ForcedStop();
            }
        }

        [Test]
        public void RequestStopAllowsRunToFinishWhileStopCallIsPending()
        {
            using var runStarted = new ManualResetEventSlim();
            using var stopEntered = new ManualResetEventSlim();
            using var releaseStop = new ManualResetEventSlim();

            StubRun(_ =>
            {
                runStarted.Set();
                stopEntered.Wait(WAIT_TIMEOUT);
            });
            _engineRunner.When(r => r.RequestStop()).Do(_ =>
            {
                stopEntered.Set();
                releaseStop.Wait(WAIT_TIMEOUT * 2);
            });

            var run = _masterTestRunner.RunAsync(null, TestFilter.Empty);
            Assert.That(runStarted.Wait(WAIT_TIMEOUT), "The run did not start");
            var stop = Task.Run(() => _masterTestRunner.RequestStop());
            bool completedWhileStopWasPending;
            try
            {
                Assert.That(stopEntered.Wait(WAIT_TIMEOUT), "The lower runner did not receive the stop");
                completedWhileStopWasPending = run.Wait(WAIT_TIMEOUT / 2);
            }
            finally
            {
                releaseStop.Set();
                Assert.That(stop.Wait(WAIT_TIMEOUT), "The stop call did not return");
                Assert.That(run.Wait(WAIT_TIMEOUT), "The run did not finish after releasing stop");
            }

            Assert.That(completedWhileStopWasPending, Is.True, "The run cannot finish while the cooperative stop is pending");
            Assert.That(run.Result.GetAttribute("timed-out"), Is.Null);
        }

        [Test]
        public void IsTestRunningIsSetWhenRunAsyncReturns()
        {
            var release = new ManualResetEventSlim();
            _engineRunner.Run(Arg.Any<ITestEventListener>(), Arg.Any<TestFilter>())
                .Returns(_ =>
                {
                    release.Wait(WAIT_TIMEOUT);
                    return new TestEngineResult();
                });

            ITestRun testRun = _masterTestRunner.RunAsync(null, TestFilter.Empty);
            bool runningWhenReturned = _masterTestRunner.IsTestRunning;

            release.Set();
            Assert.That(testRun.Wait(WAIT_TIMEOUT), "Run did not complete");
            Assert.That(runningWhenReturned, Is.True);
        }

        [Test]
        public void CallsAreAllowedAfterRunCompletes()
        {
            _engineRunner.Explore(Arg.Any<TestFilter>()).Returns(new TestEngineResult());

            using (var run = new BlockedRun(_engineRunner, _masterTestRunner))
                run.Complete();

            Assert.That(_masterTestRunner.IsTestRunning, Is.False);
            Assert.That(() => _masterTestRunner.Explore(TestFilter.Empty), Throws.Nothing);
        }

        [Test]
        public void CallsAreAllowedAfterRunThrows()
        {
            _engineRunner.Run(Arg.Any<ITestEventListener>(), Arg.Any<TestFilter>())
                .Returns(_ => throw new NUnitEngineException("Run failed"));
            _engineRunner.Explore(Arg.Any<TestFilter>()).Returns(new TestEngineResult());

            Assert.That(() => _masterTestRunner.Run(null, TestFilter.Empty), Throws.TypeOf<NUnitEngineException>());

            Assert.That(_masterTestRunner.IsTestRunning, Is.False);
            Assert.That(() => _masterTestRunner.Explore(TestFilter.Empty), Throws.Nothing);
        }

        private const string START_ASSEMBLY = "<start-suite type='Assembly' id='1' name='test.dll' fullname='test.dll' />";
        private const string START_HUNG_TEST = "<start-test id='2' name='Hangs' fullname='Tests.Hangs' />";
        private const string START_PASSING_TEST = "<start-test id='3' name='Passes' fullname='Tests.Passes' />";
        private const string END_PASSING_TEST = "<test-case id='3' name='Passes' fullname='Tests.Passes' result='Passed' />";

        [Test]
        public void ForcedStopSendsCancelledEventsForItemsInProgress()
        {
            var events = new EventCollector();
            var forced = new ManualResetEventSlim();
            _engineRunner.When(r => r.ForcedStop()).Do(_ => forced.Set());
            StubRun(listener =>
            {
                SendEvents(listener, START_ASSEMBLY, START_HUNG_TEST, START_PASSING_TEST, END_PASSING_TEST);
                forced.Wait(WAIT_TIMEOUT);
            });

            var testRun = _masterTestRunner.RunAsync(events, TestFilter.Empty);
            Assert.That(WaitForEvent(events, "start-test"), "The run did not start");
            _masterTestRunner.ForcedStop();
            Assert.That(testRun.Wait(WAIT_TIMEOUT), "Run did not complete");
            Assert.That(testRun.Result.GetAttribute("timed-out"), Is.Null);

            var names = events.Names;
            Assert.That(events.Find("test-case", "2")?.GetAttribute("label"), Is.EqualTo("Cancelled"));
            Assert.That(events.Find("test-suite", "1")?.GetAttribute("label"), Is.EqualTo("Cancelled"));
            Assert.That(names.FindAll(n => n == "test-case"), Has.Count.EqualTo(2), "Only the hung test gets a second test-case event");
            Assert.That(names.FindAll(n => n == "test-run"), Has.Count.EqualTo(1));
            Assert.That(names[names.Count - 1], Is.EqualTo("test-run"));
            Assert.That(names.IndexOf("test-suite"), Is.LessThan(names.IndexOf("test-run")));
        }

        [Test]
        public void NoCancelledEventsWithoutForcedStop()
        {
            var events = new EventCollector();
            StubRun(listener => SendEvents(listener, START_ASSEMBLY, START_HUNG_TEST));

            _masterTestRunner.Run(events, TestFilter.Empty);

            Assert.That(events.Names, Is.EqualTo(EventsWithoutCancellation));
        }

        private static readonly string[] EventsWithoutCancellation = { "start-run", "start-suite", "start-test", "test-run" };

        [Test]
        public void RunTimeoutForcesStopWhenRequestStopIsIgnored()
        {
            var forced = new ManualResetEventSlim();
            _engineRunner.When(r => r.ForcedStop()).Do(_ => forced.Set());
            StubRun(_ => forced.Wait(WAIT_TIMEOUT));

            using (var runner = CreateRunnerWithTimeout(200))
            {
                var result = runner.Run(null, TestFilter.Empty);

                _engineRunner.Received().RequestStop();
                Assert.That(forced.IsSet, "ForcedStop was not called");
                Assert.That(result.GetAttribute("timed-out"), Is.EqualTo("true"));
            }
        }

        [Test]
        public void RunTimeoutDoesNotForceStopWhenRunStopsOnRequest()
        {
            var requested = new ManualResetEventSlim();
            _engineRunner.When(r => r.RequestStop()).Do(_ => requested.Set());
            StubRun(_ => requested.Wait(WAIT_TIMEOUT));

            using (var runner = CreateRunnerWithTimeout(200))
            {
                var events = new EventCollector();
                var result = runner.Run(events, TestFilter.Empty);
                Thread.Sleep(500);

                Assert.That(requested.IsSet, "RequestStop was not called");
                _engineRunner.DidNotReceive().ForcedStop();
                Assert.That(result.GetAttribute("timed-out"), Is.EqualTo("true"));
                Assert.That(events.Find("test-run", result.GetAttribute("id")!)?.GetAttribute("timed-out"), Is.EqualTo("true"));
            }
        }

        [Test]
        public void RunTimeoutDoesNotFireAfterRunCompletes()
        {
            StubRun(_ => { });

            using (var runner = CreateRunnerWithTimeout(200))
            {
                var result = runner.Run(null, TestFilter.Empty);
                Thread.Sleep(500);

                _engineRunner.DidNotReceive().RequestStop();
                _engineRunner.DidNotReceive().ForcedStop();
                Assert.That(result.GetAttribute("timed-out"), Is.Null);
            }
        }

        [Test]
        public void ManualStopBeforeTimeoutIsNotReportedAsTimeout([Values] bool force)
        {
            using var started = new ManualResetEventSlim();
            using var stopped = new ManualResetEventSlim();
            _engineRunner.When(r => r.RequestStop()).Do(_ => stopped.Set());
            _engineRunner.When(r => r.ForcedStop()).Do(_ => stopped.Set());
            StubRun(_ =>
            {
                started.Set();
                stopped.Wait(WAIT_TIMEOUT);
            });

            using (var runner = CreateRunnerWithTimeout(60000))
            {
                var run = runner.RunAsync(null, TestFilter.Empty);
                Assert.That(started.Wait(WAIT_TIMEOUT), "The run did not start");
                if (force)
                    runner.ForcedStop();
                else
                    runner.RequestStop();

                Assert.That(run.Wait(WAIT_TIMEOUT), "The run did not complete");
                Assert.That(run.Result.GetAttribute("timed-out"), Is.Null);
            }
        }

        // Reported by oznetmaster on nunit/nunit-console#1975. The first run ends while its
        // timeout is still inside RequestStop, and a second run starts on the same runner.
        // The first timeout must not then force-stop the second run.
        [Test]
        //[Repeat(20)]
        public void RunTimeoutDoesNotStopALaterRun()
        {
            using var stopRequested = new ManualResetEventSlim();
            using var secondRunStarted = new ManualResetEventSlim();
            using var firstRequestFinished = new ManualResetEventSlim();
            bool releasedBySecondRun = false;
            int requests = 0;
            int runs = 0;

            // The first RequestStop doesn't return until the second run has started.
            _engineRunner.When(r => r.RequestStop()).Do(_ =>
            {
                if (Interlocked.Increment(ref requests) == 1)
                {
                    stopRequested.Set();
                    releasedBySecondRun = secondRunStarted.Wait(WAIT_TIMEOUT);
                    firstRequestFinished.Set();
                }
            });
            StubRun(_ =>
            {
                if (Interlocked.Increment(ref runs) == 1)
                {
                    // Lasts until its timeout calls RequestStop, then ends.
                    stopRequested.Wait(WAIT_TIMEOUT);
                }
                else
                {
                    // Longer than the stop wait, shorter than the run timeout.
                    secondRunStarted.Set();
                    Thread.Sleep(600);
                }
            });

            using (var runner = CreateRunnerWithTimeout(1000))
            {
                var firstResult = runner.Run(null, TestFilter.Empty);
                Assert.That(stopRequested.IsSet, "The first run's timeout did not fire");

                var nextResult = runner.Run(null, TestFilter.Empty);
                Assert.That(firstRequestFinished.Wait(WAIT_TIMEOUT), "The original request did not finish");
                Assert.That(releasedBySecondRun, Is.True, "The next run could not start while the earlier stop was pending");
                Thread.Sleep(300); // Let the first run's timeout handler finish.

                _engineRunner.DidNotReceive().ForcedStop();
                Assert.That(firstResult.GetAttribute("timed-out"), Is.EqualTo("true"));
                Assert.That(nextResult.GetAttribute("timed-out"), Is.Null);
            }
        }

        private MasterTestRunner CreateRunnerWithTimeout(int timeout)
        {
            var package = new TestPackage("test.dll");
            package.AddSetting(SettingDefinitions.TestRunTimeout.WithValue(timeout), true);
            return new MasterTestRunner(_services, package) { StopWaitTimeout = 200 };
        }

        // Stubs the engine runner's Run to call the action with the
        // listener it was given, then return an empty result.
        private void StubRun(Action<ITestEventListener> action)
        {
            _engineRunner.Run(Arg.Any<ITestEventListener>(), Arg.Any<TestFilter>())
                .Returns(call =>
                {
                    action(call.ArgAt<ITestEventListener>(0));
                    return new TestEngineResult();
                });
        }

        private static void SendEvents(ITestEventListener listener, params string[] reports)
        {
            foreach (var report in reports)
                listener.OnTestEvent(report);
        }

        private static bool WaitForEvent(EventCollector events, string name)
        {
            return SpinWait.SpinUntil(() => events.Names.Contains(name), WAIT_TIMEOUT);
        }

        private sealed class EventCollector : ITestEventListener
        {
            private readonly List<XmlNode> _events = new List<XmlNode>();

            public List<string> Names
            {
                get
                {
                    lock (_events)
                        return _events.ConvertAll(e => e.Name);
                }
            }

            public XmlNode? Find(string name, string id)
            {
                lock (_events)
                    return _events.FindLast(e => e.Name == name && e.GetAttribute("id") == id);
            }

            public void OnTestEvent(string report)
            {
                var node = XmlHelper.CreateXmlNode(report);
                lock (_events)
                    _events.Add(node);
            }
        }

        /// <summary>
        /// Starts an asynchronous run whose engine runner blocks in Run
        /// until Complete or Dispose is called.
        /// </summary>
        private sealed class BlockedRun : IDisposable
        {
            private readonly ManualResetEventSlim _entered = new ManualResetEventSlim();
            private readonly ManualResetEventSlim _release = new ManualResetEventSlim();
            private readonly ITestRun _testRun;

            public BlockedRun(ITestEngineRunner engineRunner, MasterTestRunner masterTestRunner)
            {
                engineRunner.Run(Arg.Any<ITestEventListener>(), Arg.Any<TestFilter>())
                    .Returns(_ =>
                    {
                        _entered.Set();
                        _release.Wait(WAIT_TIMEOUT);
                        return new TestEngineResult();
                    });

                _testRun = masterTestRunner.RunAsync(null, TestFilter.Empty);

                Assert.That(_entered.Wait(WAIT_TIMEOUT), "Engine runner's Run was not called");
            }

            public void Complete()
            {
                _release.Set();
                Assert.That(_testRun.Wait(WAIT_TIMEOUT), "Run did not complete");
            }

            public void Dispose()
            {
                _release.Set();
                _testRun.Wait(WAIT_TIMEOUT);
            }
        }
    }
}
