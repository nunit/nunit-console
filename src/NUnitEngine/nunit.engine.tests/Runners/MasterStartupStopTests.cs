// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System;
using System.Threading;
using System.Threading.Tasks;
using NSubstitute;
using NUnit.Engine.Services;
using NUnit.Engine.Services.Tests.Fakes;
using NUnit.Framework;

namespace NUnit.Engine.Runners.Tests
{
    /// <summary>Controls the first runner acquisition independently of the asynchronous worker's scheduling.</summary>
    public class MasterStartupStopTests
    {
        private const int TIMEOUT = 10000;

        [Test]
        public void StopBeforeEngineRunnerIsCreatedIsRetained([Values] bool force)
        {
            using (var entered = new ManualResetEventSlim())
            using (var release = new ManualResetEventSlim())
            {
                var lower = Substitute.For<ITestEngineRunner>();
                int stopCalls = 0;
                int uncontrolledRuns = 0;
                lower.When(r => r.RequestStop()).Do(_ => Interlocked.Increment(ref stopCalls));
                lower.When(r => r.ForcedStop()).Do(_ => Interlocked.Increment(ref stopCalls));
                lower.Run(Arg.Any<ITestEventListener>(), Arg.Any<TestFilter>()).Returns(_ =>
                {
                    if (Volatile.Read(ref stopCalls) == 0)
                        Interlocked.Increment(ref uncontrolledRuns);
                    return new TestEngineResult("<test-suite type='Assembly' name='test.dll' result='Passed' total='1' passed='1' />");
                });

                var services = new ServiceContext();
                services.Add(new ExtensionService());
                services.Add(new FakeProjectService());
                services.Add(new FakeRuntimeService());
                services.Add(new BlockingFactory(lower, entered, release));
                services.ServiceManager.StartServices();

                try
                {
                    using (var master = new MasterTestRunner(services, new TestPackage("test.dll")))
                    {
                        var run = master.RunAsync(null, TestFilter.Empty);
                        Exception stopError = null;
                        try
                        {
                            Assert.That(entered.Wait(TIMEOUT), Is.True, "The factory was not entered");
                            Assert.That(master.IsTestRunning, Is.True, "The asynchronous run has not started");
                            try { master.StopRun(force); }
                            catch (Exception ex) { stopError = ex; }
                        }
                        finally
                        {
                            release.Set();
                            Assert.That(run.Wait(TIMEOUT), Is.True, "The released run did not finish");
                        }

                        Assert.Multiple(() =>
                        {
                            Assert.That(stopError, Is.Null, "Stop must not throw before the runner exists");
                            Assert.That(uncontrolledRuns, Is.Zero, "The early stop was lost and execution proceeded");
                            Assert.That(run.Result.SelectSingleNode("test-suite/@label")?.Value, Is.EqualTo("Cancelled"));
                            Assert.That(master.IsTestRunning, Is.False);
                        });

                        master.Run(null, TestFilter.Empty);
                        Assert.That(uncontrolledRuns, Is.EqualTo(1), "A later independent run inherited the stop");
                    }
                }
                finally { services.ServiceManager.Dispose(); }
            }
        }

        [Test]
        public void RequestStopAllowsRunToFinishWhileStopCallIsPending()
        {
            using (var factoryEntered = new ManualResetEventSlim())
            using (var releaseFactory = new ManualResetEventSlim(true))
            using (var runStarted = new ManualResetEventSlim())
            using (var stopEntered = new ManualResetEventSlim())
            using (var releaseStop = new ManualResetEventSlim())
            {
                var lower = Substitute.For<ITestEngineRunner>();
                lower.Run(Arg.Any<ITestEventListener>(), TestFilter.Empty).Returns(_ =>
                {
                    runStarted.Set();
                    stopEntered.Wait(TIMEOUT);
                    return new TestEngineResult("<test-suite type='Assembly' result='Passed' total='1' passed='1' />");
                });
                lower.When(r => r.RequestStop()).Do(_ =>
                {
                    stopEntered.Set();
                    releaseStop.Wait(TIMEOUT * 2);
                });

                var services = new ServiceContext();
                services.Add(new ExtensionService());
                services.Add(new FakeProjectService());
                services.Add(new FakeRuntimeService());
                services.Add(new BlockingFactory(lower, factoryEntered, releaseFactory));
                services.ServiceManager.StartServices();

                try
                {
                    using (var master = new MasterTestRunner(services, new TestPackage("test.dll")))
                    {
                        var run = master.RunAsync(null, TestFilter.Empty);
                        Assert.That(runStarted.Wait(TIMEOUT), "The run did not start");
                        var stop = Task.Run(() => master.StopRun(false));
                        bool completedWhileStopWasPending;
                        try
                        {
                            Assert.That(stopEntered.Wait(TIMEOUT), "The lower runner did not receive the stop");
                            completedWhileStopWasPending = run.Wait(TIMEOUT / 2);
                        }
                        finally
                        {
                            releaseStop.Set();
                            Assert.That(stop.Wait(TIMEOUT), "The stop call did not return");
                            Assert.That(run.Wait(TIMEOUT), "The run did not finish after releasing stop");
                        }

                        Assert.That(completedWhileStopWasPending, Is.True, "The run cannot finish while the cooperative stop is pending");
                    }
                }
                finally { services.ServiceManager.Dispose(); }
            }
        }

        [Test]
        public void StopDoesNotStartAQueuedAssembly([Values] bool force)
        {
            using (var firstStarted = new ManualResetEventSlim())
            using (var firstStopped = new ManualResetEventSlim())
            using (var releaseFirst = new ManualResetEventSlim())
            {
                var package = new TestPackage(new[] { "first.dll", "queued.dll" });
                var first = Substitute.For<ITestEngineRunner>();
                var queued = Substitute.For<ITestEngineRunner>();
                first.When(r => r.RequestStop()).Do(_ => firstStopped.Set());
                first.When(r => r.ForcedStop()).Do(_ => firstStopped.Set());
                first.Run(Arg.Any<ITestEventListener>(), TestFilter.Empty).Returns(_ =>
                {
                    firstStarted.Set();
                    if (!releaseFirst.Wait(TIMEOUT))
                        throw new TimeoutException("The active assembly was not released");
                    return new TestEngineResult("<test-suite type='Assembly' result='Failed' label='Cancelled' total='0' />");
                });

                var services = new ServiceContext();
                using (var runner = new SequentialRunner(services, package, first, queued))
                {
                    var run = Task.Run(() => runner.Run(Substitute.For<ITestEventListener>(), TestFilter.Empty));
                    try
                    {
                        Assert.That(firstStarted.Wait(TIMEOUT), Is.True);
                        if (force)
                            runner.ForcedStop();
                        else
                            runner.RequestStop();
                        Assert.That(firstStopped.Wait(TIMEOUT), Is.True);
                    }
                    finally
                    {
                        releaseFirst.Set();
                        Assert.That(run.Wait(TIMEOUT), Is.True);
                    }

                    queued.DidNotReceive().Run(Arg.Any<ITestEventListener>(), Arg.Any<TestFilter>());
                    Assert.That(run.Result.XmlNodes[1].SelectSingleNode("@label")?.Value, Is.EqualTo("Cancelled"));
                }
            }
        }

        private sealed class SequentialRunner : AggregatingTestRunner
        {
            private readonly ITestEngineRunner _first;
            private readonly ITestEngineRunner _queued;

            public SequentialRunner(IServiceLocator services, TestPackage package,
                ITestEngineRunner first, ITestEngineRunner queued) : base(services, package)
            {
                _first = first;
                _queued = queued;
            }

            protected override ITestEngineRunner CreateRunner(TestPackage package)
            {
                return package.Name == "first.dll" ? _first : _queued;
            }
        }

        private sealed class BlockingFactory : FakeService, ITestRunnerFactory
        {
            private readonly ITestEngineRunner _runner;
            private readonly ManualResetEventSlim _entered;
            private readonly ManualResetEventSlim _release;

            public BlockingFactory(ITestEngineRunner runner, ManualResetEventSlim entered, ManualResetEventSlim release)
            {
                _runner = runner;
                _entered = entered;
                _release = release;
            }

            public ITestEngineRunner MakeTestRunner(TestPackage package)
            {
                _entered.Set();
                if (!_release.Wait(TIMEOUT))
                    throw new TimeoutException("Runner construction was not released");
                return _runner;
            }
        }
    }
}
