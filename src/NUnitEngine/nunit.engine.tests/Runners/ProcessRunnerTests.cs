// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

// Normally, these tests are run as unit tests. No process is actually launched
// but we verify that the proper calls are made. When making changes to the code,
// it may be convenient to actually use TestAgency and launch agent processes,
// running the tests. To do so, uncomment the following #define.
//#define TESTAGENCY_INTEGRATION

using System;
using System.IO;
using NUnit.Common;
using NUnit.Engine.Services;
using NUnit.Framework;
using NSubstitute;
using System.Collections.Generic;
using NUnit.Framework.Constraints;

namespace NUnit.Engine.Runners
{
#if TESTAGENCY_INTEGRATION
    [TestFixture("net462")]
    [TestFixture("net35")]
    [TestFixture("net8.0")]
    [TestFixture("net7.0")]
    [TestFixture("net6.0")]
    [TestFixture("netcoreapp3.1")]
#endif
    public class ProcessRunnerTests : ITestEventListener
    {
        private TestPackage _package;
        private ProcessRunner _processRunner;
        private ITestEngineRunner? _remoteRunner;
        // Set by Initialize, except in TESTAGENCY_INTEGRATION builds,
        // which don't compile the tests that use them.
        private ITestAgent _agent = null!;
        private TestAgentService _agency = null!;

        private string _runtimeDir = "net462";

#if TESTAGENCY_INTEGRATION
        public ProcessRunnerTests(string runtimeDir)
        {
            _runtimeDir = runtimeDir;
        }
#else
#endif

        [SetUp]
        public void Initialize()
        {
            var assemblyPath = Path.Combine(TestContext.CurrentContext.TestDirectory, $"../testdata/{_runtimeDir}/mock-assembly.dll");
            Assert.That(File.Exists(assemblyPath), Is.True);
            _package = new TestPackage(assemblyPath).SubPackages[0];
            _package.AddSetting(
                SettingDefinitions.TargetFrameworkName.WithValue(
                    _runtimeDir.StartsWith("net4") || _runtimeDir.StartsWith("net3")
                        ? ".NETFramework,Version=v4.6.2"
                        : ".NETCoreApp,Version=v8.0.0"), false);

            var context = Substitute.For<IServiceLocator>();

#if TESTAGENCY_INTEGRATION
            // We actually run the test
            var agency = new TestAgency() { ServiceContext = context };
            context.GetService<TestAgency>().Returns(agency);
            agency.StartService();
#else
            // Create Substitutes for All Components
            _remoteRunner = Substitute.For<ITestEngineRunner>();
            _remoteRunner.Load().Returns(new TestEngineResult("<LOAD_RESULT />"));
            _remoteRunner.CountTestCases(TestFilter.Empty).Returns(42);
            _remoteRunner.Explore(TestFilter.Empty).Returns(new TestEngineResult("<EXPLORE_RESULT />"));
            _remoteRunner.Run(this, TestFilter.Empty).Returns(new TestEngineResult("<RUN_RESULT />"));
            var asyncResult = new AsyncTestEngineResult();
            asyncResult.SetResult(new TestEngineResult("<RUN_ASYNC_RESULT />"));
            _remoteRunner.RunAsync(this, TestFilter.Empty).Returns(asyncResult);

            var agent = Substitute.For<ITestAgent>();
            agent.Id.Returns(Guid.NewGuid());
            agent.CreateRunner(_package).ReturnsForAnyArgs(_remoteRunner);
            _agent = agent;

            var agency = Substitute.For<TestAgentService>();
            agency.GetAgent(_package).ReturnsForAnyArgs(agent);
            _agency = agency;

            context.GetService<TestAgentService>().Returns(agency);
#endif

            _processRunner = new ProcessRunner(context, _package);
        }

        [TearDown]
        public void Cleanup()
        {
            _remoteRunner?.Dispose();
            _processRunner?.Dispose();
        }

        [Test]
        public void Load()
        {
            TestEngineResult result = _processRunner.Load();
#if TESTAGENCY_INTEGRATION
            CheckBasicResult(result);
#else
            _remoteRunner?.Received().Load();
            Assert.That(result.Xml.Name, Is.EqualTo("LOAD_RESULT"));
#endif
        }

        [Test]
        public void CountTestCases()
        {
            int count = _processRunner.CountTestCases(TestFilter.Empty);
#if TESTAGENCY_INTEGRATION
            Assert.That(count, Is.EqualTo(MockAssembly.Tests));
#else
            _remoteRunner?.Received().CountTestCases(TestFilter.Empty);
            Assert.That(count, Is.EqualTo(42));
#endif
        }

        [Test]
        public void Explore()
        {
            var result = _processRunner.Explore(TestFilter.Empty);
#if TESTAGENCY_INTEGRATION
            CheckBasicResult(result);
#else
            _remoteRunner?.Received().Explore(TestFilter.Empty);
            Assert.That(result.Xml.Name, Is.EqualTo("EXPLORE_RESULT"));
#endif
        }

        [Test]
        public void Run()
        {
            var result = _processRunner.Run(this, TestFilter.Empty);
#if TESTAGENCY_INTEGRATION
            CheckRunResult(result);
#else
            _remoteRunner?.Received().Run(this, TestFilter.Empty);
            Assert.That(result.Xml.Name, Is.EqualTo("RUN_RESULT"));
#endif
        }

        [Test]
        public void RunAsync()
        {
            var asyncResult = _processRunner.RunAsync(this, TestFilter.Empty);
            Assert.That(asyncResult.Wait(-1), Is.True);
            Assert.That(asyncResult.IsComplete, Is.True);
#if TESTAGENCY_INTEGRATION
            CheckRunResult(asyncResult.EngineResult);
#else
            _remoteRunner?.Received().RunAsync(this, TestFilter.Empty);
            Assert.That(asyncResult.EngineResult.Xml.Name, Is.EqualTo("RUN_ASYNC_RESULT"));
#endif
        }

#if TESTAGENCY_INTEGRATION
        private void CheckBasicResult(TestEngineResult result)
        {
            foreach (var node in result.XmlNodes)
                CheckBasicResult(node);
        }

        private void CheckBasicResult(XmlNode node)
        {
            Assert.That(node.Name, Is.EqualTo("test-suite"));
            Assert.That(node.GetAttribute("testcasecount", 0), Is.EqualTo(MockAssembly.Tests));
            Assert.That(node.GetAttribute("runstate"), Is.EqualTo("Runnable"));
        }

        private void CheckRunResult(TestEngineResult result)
        {
            foreach (var node in result.XmlNodes)
                CheckRunResult(node);
        }

        private void CheckRunResult(XmlNode result)
        {
            CheckBasicResult(result);
            Assert.That(result.GetAttribute("passed", 0), Is.EqualTo(MockAssembly.Passed_Raw));
            Assert.That(result.GetAttribute("failed", 0), Is.EqualTo(MockAssembly.Failed_Raw));
            Assert.That(result.GetAttribute("skipped", 0), Is.EqualTo(MockAssembly.Skipped));
            Assert.That(result.GetAttribute("inconclusive", 0), Is.EqualTo(MockAssembly.Inconclusive));
        }
#else
        [Test]
        public void FailedPreRunAcquisitionIsConsumedByAsyncRun()
        {
            int attempts = 0;
            _agency.GetAgent(_package).Returns(_ => ++attempts == 1
                ? throw new NUnitEngineException("First acquisition failed") : _agent);

            Assert.That(_processRunner.CountTestCasesForRun(TestFilter.Empty), Is.Zero);
            var failedRun = _processRunner.RunAsync(this, TestFilter.Empty);
            Assert.That(failedRun.Wait(10000), Is.True);
            Assert.That(failedRun.EngineResult.Xml.GetAttribute("label"), Is.EqualTo("Error"));
            Assert.That(failedRun.EngineResult.Xml.SelectSingleNode("failure/message")?.InnerText,
                Does.Contain("First acquisition failed"));
            Assert.That(attempts, Is.EqualTo(1));

            Assert.That(_processRunner.Run(this, TestFilter.Empty).Xml.Name, Is.EqualTo("RUN_RESULT"));
            Assert.That(attempts, Is.EqualTo(2));
        }

        [Test]
        public void RequestStop()
        {
            _processRunner.ForceRemoteRunnerCreation();
            _processRunner.RequestStop();
            _remoteRunner?.Received().RequestStop();
        }

        [Test]
        public void ForcedStopIsForwardedWhenAgentCannotBeTerminated()
        {
            _processRunner.ForceRemoteRunnerCreation();
            _processRunner.ForcedStop();
            _agency.Received().TerminateAgent(_agent);
            _remoteRunner?.Received().ForcedStop();
        }

        [Test]
        public void ForcedStopTerminatesAgentWhenPossible()
        {
            _agency.TerminateAgent(_agent).Returns(true);

            _processRunner.ForceRemoteRunnerCreation();
            _processRunner.ForcedStop();

            _agency.Received().TerminateAgent(_agent);
            _remoteRunner?.DidNotReceive().ForcedStop();
        }

        [Test]
        public void ForcedStopIsIgnoredWhenNoAgentExists()
        {
            Assert.That(() => _processRunner.ForcedStop(), Throws.Nothing);
            _agency.DidNotReceive().TerminateAgent(Arg.Any<ITestAgent>());
        }

        [Test]
        public void RunReportsCancelledWhenAgentIsTerminated()
        {
            var result = RunAndTerminateAgent();

            Assert.That(result.Xml.GetAttribute("result"), Is.EqualTo("Failed"));
            Assert.That(result.Xml.GetAttribute("label"), Is.EqualTo("Cancelled"));
            Assert.That(result.Xml.SelectSingleNode("failure/message")?.InnerText, Does.Contain("forcibly stopped"));
        }

        [Test]
        public void TerminatedAgentIsReturnedAndReplacedOnNextRun()
        {
            RunAndTerminateAgent();
            _agency.Received(1).ReturnAgent(_agent);

            // The remote runner stub returns RUN_RESULT after its first, blocked call.
            var result = _processRunner.Run(this, TestFilter.Empty);

            Assert.That(result.Xml.Name, Is.EqualTo("RUN_RESULT"));
            _agency.Received(2).GetAgent(Arg.Any<TestPackage>());
        }

        [Test]
        public void DisposeAfterTerminationWithoutRunReturnsAgent()
        {
            _agency.TerminateAgent(_agent).Returns(true);
            _remoteRunner!.When(r => r.Unload()).Do(_ => throw new IOException("Connection closed by agent"));

            _processRunner.ForceRemoteRunnerCreation();
            _processRunner.ForcedStop();

            Assert.That(() => _processRunner.Dispose(), Throws.Nothing);
            _remoteRunner!.DidNotReceive().Unload();
            _agency.Received(1).ReturnAgent(_agent);
        }

        // Runs with a remote runner whose first Run blocks until the agent is
        // terminated and then fails the way a broken connection does. Later
        // calls return RUN_RESULT.
        private TestEngineResult RunAndTerminateAgent()
        {
            var entered = new System.Threading.ManualResetEventSlim();
            var killed = new System.Threading.ManualResetEventSlim();
            int calls = 0;

            _agency.TerminateAgent(_agent).Returns(_ =>
            {
                killed.Set();
                return true;
            });
            _remoteRunner!.Run(this, TestFilter.Empty).Returns(_ =>
            {
                if (System.Threading.Interlocked.Increment(ref calls) > 1)
                    return new TestEngineResult("<RUN_RESULT />");

                entered.Set();
                killed.Wait(10000);
                throw new IOException("Connection closed by agent");
            });

            var run = System.Threading.Tasks.Task.Run(() => _processRunner.Run(this, TestFilter.Empty));
            Assert.That(entered.Wait(10000), "Remote runner's Run was not called");

            _processRunner.ForcedStop();

            Assert.That(run.Wait(10000), "Run did not complete after the agent was terminated");
            return run.Result;
        }
#endif

        public void OnTestEvent(string report)
        {
             // Do nothing
        }
    }
}
