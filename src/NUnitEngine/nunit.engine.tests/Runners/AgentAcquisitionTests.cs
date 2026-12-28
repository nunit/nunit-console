// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System;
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
