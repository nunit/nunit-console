// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System;
using System.Threading;
using System.Xml;
using NSubstitute;
using NUnit.Common;
using NUnit.Engine.Services;
using NUnit.Framework;

namespace NUnit.Engine.Runners
{
    /// <summary>
    /// Exercises the initial test count and execution through the master runner
    /// with real assembly runners and a controlled agent acquisition failure.
    /// </summary>
    public class AgentAcquisitionTests
    {
        private static readonly string[] MultipleAssemblies = { "failed.dll", "healthy.dll" };
        private FakeServiceContext _services;
        private TestAgentService _agency;

        [SetUp]
        public void SetUp()
        {
            _services = new FakeServiceContext();
            _services.Initialize();
            _agency = Substitute.For<TestAgentService>();
            _services.Add(_agency);
            _services.TestRunnerFactory.MakeTestRunner(Arg.Any<TestPackage>()).Returns(c =>
            {
                var package = c.Arg<TestPackage>();
                var leaves = package.Select(p => !p.HasSubPackages);
                return leaves.Count > 1
                    ? new AggregatingTestRunner(_services, package, 2)
                    : (ITestEngineRunner)new ProcessRunner(_services, leaves[0]);
            });
        }

        [TearDown]
        public void TearDown()
        {
            _services.ServiceManager.Dispose();
            _agency.Dispose();
        }

        [Test]
        public void FailedAcquisitionIsReportedOnce([Values] bool multipleAssemblies, [Values] bool asynchronous)
        {
            var package = multipleAssemblies ? new TestPackage(MultipleAssemblies) : new TestPackage("failed.dll");
            var failed = package.SubPackages[0];
            int attempts = 0;
            _agency.GetAgent(failed).Returns(_ => throw new NUnitEngineException("Connection failure " + ++attempts));
            ITestAgent? healthyAgent = multipleAssemblies ? CreateHealthyAgent(package.SubPackages[1]) : null;

            using (var runner = new MasterTestRunner(_services, package))
            {
                XmlNode result = Run(runner, asynchronous);
                Assert.That(result.SelectSingleNode("test-suite[@name='failed.dll']/failure/message")?.InnerText,
                    Does.Contain("Connection failure 1"));
                Assert.That(result.SelectSingleNode("test-suite[@name='failed.dll']")?.GetAttribute("label"), Is.EqualTo("Error"));
                Assert.That(attempts, Is.EqualTo(1));
                if (healthyAgent is not null)
                {
                    Assert.That(result.SelectSingleNode("test-suite[@name='healthy.dll']")?.GetAttribute("result"), Is.EqualTo("Passed"));
                    _agency.Received(1).ReturnAgent(healthyAgent);
                }
            }
        }

        [Test]
        public void ANewRunCanAcquireAnAgentAfterFailure()
        {
            var package = new TestPackage("recover.dll");
            var leaf = package.SubPackages[0];
            var agent = CreateHealthyAgent(leaf);
            int attempts = 0;
            _agency.GetAgent(leaf).Returns(_ => ++attempts == 1
                ? throw new NUnitEngineException("First acquisition failed") : agent);

            using (var runner = new MasterTestRunner(_services, package))
            {
                Assert.That(runner.Run(null, TestFilter.Empty).GetAttribute("result"), Is.EqualTo("Failed"));
                Assert.That(runner.Run(null, TestFilter.Empty).GetAttribute("result"), Is.EqualTo("Passed"));
                Assert.That(attempts, Is.EqualTo(2));
                _agency.Received(1).ReturnAgent(agent);
            }
        }

        [Test]
        public void StandaloneCountCanBeFollowedBySuccessfulRun()
        {
            var package = new TestPackage("recover.dll");
            var leaf = package.SubPackages[0];
            var agent = CreateHealthyAgent(leaf);
            int attempts = 0;
            _agency.GetAgent(leaf).Returns(_ => ++attempts == 1
                ? throw new NUnitEngineException("First acquisition failed") : agent);

            using (var runner = new MasterTestRunner(_services, package))
            {
                Assert.That(runner.CountTestCases(TestFilter.Empty), Is.Zero);
                Assert.That(runner.Run(null, TestFilter.Empty).GetAttribute("result"), Is.EqualTo("Passed"));
                Assert.That(attempts, Is.EqualTo(2));
            }
        }

        [Test]
        public void ExplicitAgentLimitAcquiresOnlyDuringExecution()
        {
            var package = new TestPackage("failed.dll");
            package.AddSetting(SettingDefinitions.MaxAgents.WithValue(1), true);
            var leaf = package.SubPackages[0];
            _agency.GetAgent(leaf).Returns(_ => throw new NUnitEngineException("Connection failure"));

            using (var runner = new MasterTestRunner(_services, package))
            {
                Assert.That(runner.Run(null, TestFilter.Empty).GetAttribute("result"), Is.EqualTo("Failed"));
                _agency.Received(1).GetAgent(leaf);
            }
        }

        [Test]
        public void StopDuringAgentStartupIsRetained([Values] bool force, [Values] bool explicitLimit, [Values] bool waitingForRunner)
        {
            using var entered = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            var package = new TestPackage("starting.dll");
            if (explicitLimit)
                package.AddSetting(SettingDefinitions.MaxAgents.WithValue(1), true);
            var leaf = package.SubPackages[0];

            int stopCalls = 0;
            int uncontrolledRuns = 0;
            var remoteRunner = Substitute.For<ITestEngineRunner>();
            remoteRunner.CountTestCases(TestFilter.Empty).Returns(1);
            remoteRunner.When(r => r.RequestStop()).Do(_ => Interlocked.Increment(ref stopCalls));
            remoteRunner.When(r => r.ForcedStop()).Do(_ => Interlocked.Increment(ref stopCalls));
            remoteRunner.Run(Arg.Any<ITestEventListener>(), TestFilter.Empty).Returns(_ =>
            {
                if (Volatile.Read(ref stopCalls) == 0)
                    Interlocked.Increment(ref uncontrolledRuns);
                return new TestEngineResult($"<test-suite type='Assembly' id='{leaf.ID}' name='{leaf.Name}' result='Passed' testcasecount='1' total='1' passed='1' failed='0' />");
            });

            void WaitAtStartupGate()
            {
                entered.Set();
                if (!release.Wait(10000))
                    throw new TimeoutException("Agent startup was not released");
            }

            var agent = Substitute.For<ITestAgent>();
            agent.Id.Returns(Guid.NewGuid());
            agent.CreateRunner(leaf).Returns(_ =>
            {
                if (waitingForRunner)
                    WaitAtStartupGate();
                return remoteRunner;
            });
            // Model a provider that cannot terminate an agent, so forced stop must be forwarded.
            _agency.TerminateAgent(agent).Returns(false);
            _agency.GetAgent(leaf).Returns(_ =>
            {
                if (!waitingForRunner)
                    WaitAtStartupGate();
                return agent;
            });

            using var master = new MasterTestRunner(_services, package);
            var run = master.RunAsync(null, TestFilter.Empty);
            try
            {
                Assert.That(entered.Wait(10000), Is.True, "Agent startup did not reach the gate");
                if (force)
                    master.ForcedStop();
                else
                    master.RequestStop();
            }
            finally
            {
                release.Set();
                Assert.That(run.Wait(10000), Is.True, "The released run did not finish");
            }

            Assert.Multiple(() =>
            {
                Assert.That(uncontrolledRuns, Is.Zero, "The startup stop was lost and execution proceeded");
                Assert.That(run.Result.SelectSingleNode("test-suite/@label")?.Value, Is.EqualTo("Cancelled"));
            });
            remoteRunner.DidNotReceive().Run(Arg.Any<ITestEventListener>(), TestFilter.Empty);
            _agency.Received(1).ReturnAgent(agent);
        }

        [Test]
        public void StopDuringPreCountDoesNotAcquireFurtherAssemblies([Values] bool force)
        {
            using var entered = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            var package = new TestPackage(MultipleAssemblies);
            var first = package.SubPackages[0];
            var remaining = package.SubPackages[1];
            _services.TestRunnerFactory.MakeTestRunner(Arg.Any<TestPackage>()).Returns(c =>
            {
                var requested = c.Arg<TestPackage>();
                var leaves = requested.Select(p => !p.HasSubPackages);
                return leaves.Count > 1
                    ? new AggregatingTestRunner(_services, requested, 1)
                    : (ITestEngineRunner)new ProcessRunner(_services, leaves[0]);
            });

            var firstAgent = CreateHealthyAgent(first);
            _agency.GetAgent(first).Returns(_ =>
            {
                entered.Set();
                if (!release.Wait(10000))
                    throw new TimeoutException("Pre-count acquisition was not released");
                return firstAgent;
            });
            CreateHealthyAgent(remaining);

            using var master = new MasterTestRunner(_services, package);
            var run = master.RunAsync(null, TestFilter.Empty);
            try
            {
                Assert.That(entered.Wait(10000), Is.True);
                if (force)
                    master.ForcedStop();
                else
                    master.RequestStop();
            }
            finally
            {
                release.Set();
                Assert.That(run.Wait(10000), Is.True);
            }

            _agency.DidNotReceive().GetAgent(remaining);
            _agency.Received(1).ReturnAgent(firstAgent);
            Assert.That(run.Result.SelectNodes("test-suite[@label='Cancelled']")!.Count, Is.EqualTo(2));
        }

        [Test]
        public void StopDoesNotStartAQueuedAssembly([Values] bool force)
        {
            using var firstStarted = new ManualResetEventSlim();
            using var firstStopped = new ManualResetEventSlim();
            using var releaseFirst = new ManualResetEventSlim();
            var package = new TestPackage(MultipleAssemblies);
            package.AddSetting(SettingDefinitions.MaxAgents.WithValue(1), true);
            var first = package.SubPackages[0];
            var queued = package.SubPackages[1];
            _services.TestRunnerFactory.MakeTestRunner(Arg.Any<TestPackage>()).Returns(c =>
            {
                var requestedPackage = c.Arg<TestPackage>();
                var leaves = requestedPackage.Select(p => !p.HasSubPackages);
                return leaves.Count > 1
                    ? new AggregatingTestRunner(_services, requestedPackage, 1)
                    : (ITestEngineRunner)new ProcessRunner(_services, leaves[0]);
            });

            var firstAgent = CreateHealthyAgent(first);
            var firstRunner = firstAgent.CreateRunner(first);
            firstRunner.When(r => r.RequestStop()).Do(_ => firstStopped.Set());
            firstRunner.When(r => r.ForcedStop()).Do(_ => firstStopped.Set());
            firstRunner.Run(Arg.Any<ITestEventListener>(), TestFilter.Empty).Returns(_ =>
            {
                firstStarted.Set();
                if (!releaseFirst.Wait(10000))
                    throw new TimeoutException("The first assembly was not released");
                return new TestEngineResult($"<test-suite type='Assembly' id='{first.ID}' name='{first.Name}' result='Failed' label='Cancelled' total='0' passed='0' failed='0' />");
            });

            int queuedRuns = 0;
            var queuedAgent = CreateHealthyAgent(queued);
            queuedAgent.CreateRunner(queued).Run(Arg.Any<ITestEventListener>(), TestFilter.Empty).Returns(_ =>
            {
                Interlocked.Increment(ref queuedRuns);
                return new TestEngineResult($"<test-suite type='Assembly' id='{queued.ID}' name='{queued.Name}' result='Passed' total='1' passed='1' failed='0' />");
            });

            using var master = new MasterTestRunner(_services, package);
            var run = master.RunAsync(null, TestFilter.Empty);
            try
            {
                Assert.That(firstStarted.Wait(10000), Is.True, "The first assembly did not start");
                _agency.DidNotReceive().GetAgent(queued);
                if (force)
                    master.ForcedStop();
                else
                    master.RequestStop();
                Assert.That(firstStopped.Wait(10000), Is.True, "The active assembly did not receive the stop");
            }
            finally
            {
                releaseFirst.Set();
                Assert.That(run.Wait(10000), Is.True, "The released run did not finish");
            }

            Assert.Multiple(() =>
            {
                Assert.That(queuedRuns, Is.Zero, "An assembly that was still queued at stop entered execution");
                Assert.That(run.Result.SelectSingleNode($"test-suite[@id='{queued.ID}']/@label")?.Value, Is.EqualTo("Cancelled"));
            });
            _agency.DidNotReceive().GetAgent(queued);
            _agency.Received(1).ReturnAgent(firstAgent);
        }

        [Test]
        public void FailureCountingTestsAfterAcquisitionStillAllowsExecution()
        {
            var package = new TestPackage("healthy.dll");
            var leaf = package.SubPackages[0];
            var agent = CreateHealthyAgent(leaf);
            agent.CreateRunner(leaf).CountTestCases(TestFilter.Empty).Returns(_ => throw new NUnitEngineException("Count failed"));

            using (var runner = new MasterTestRunner(_services, package))
            {
                Assert.That(runner.Run(null, TestFilter.Empty).GetAttribute("result"), Is.EqualTo("Passed"));
                _agency.Received(1).GetAgent(leaf);
                _agency.Received(1).ReturnAgent(agent);
            }
        }

        private ITestAgent CreateHealthyAgent(TestPackage package)
        {
            var remoteRunner = Substitute.For<ITestEngineRunner>();
            remoteRunner.CountTestCases(TestFilter.Empty).Returns(1);
            remoteRunner.Run(Arg.Any<ITestEventListener>(), TestFilter.Empty).Returns(_ => new TestEngineResult(
                $"<test-suite type='Assembly' id='{package.ID}' name='{package.Name}' result='Passed' testcasecount='1' total='1' passed='1' failed='0' skipped='0' inconclusive='0' asserts='1' />"));
            var agent = Substitute.For<ITestAgent>();
            agent.Id.Returns(Guid.NewGuid());
            agent.CreateRunner(package).Returns(remoteRunner);
            _agency.GetAgent(package).Returns(agent);
            return agent;
        }

        private static XmlNode Run(MasterTestRunner runner, bool asynchronous)
        {
            if (!asynchronous)
                return runner.Run(null, TestFilter.Empty);

            var run = runner.RunAsync(null, TestFilter.Empty);
            Assert.That(run.Wait(10000), Is.True, "Run did not complete");
            return run.Result;
        }
    }
}
