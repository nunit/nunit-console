// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using NSubstitute;
using NUnit.Common;
using NUnit.Engine.Services;
using NUnit.Framework;

namespace NUnit.Engine.Runners
{
    /// <summary>
    /// Tests stopping a run of several assemblies through the master runner,
    /// using real assembly runners and agents that don't run any tests.
    /// </summary>
    public class StopRunTests
    {
        private const int TIMEOUT = 10000;

        private FakeServiceContext _services;
        private TestAgentService _agency;
        private List<string> _assembliesRun;
        private CountdownEvent _running = null!; // Set by CreatePackage

        [SetUp]
        public void SetUp()
        {
            _assembliesRun = new List<string>();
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
            _running?.Dispose();
        }

        // Without a limit, two assemblies run at once and all the agents are started first
        [Test]
        public void WaitingAssembliesAreNotRunAfterStop([Values(1, 2, null)] int? maxAgents, [Values] bool force)
        {
            int runningAtOnce = maxAgents ?? 2;
            var package = CreatePackage(4, runningAtOnce);
            if (maxAgents is not null)
                package.AddSetting(SettingDefinitions.MaxAgents.WithValue(maxAgents.Value), true);

            XmlNode result = RunAndStop(package, force);

            Assert.Multiple(() =>
            {
                Assert.That(_assembliesRun, Is.EquivalentTo(package.SubPackages.Take(runningAtOnce).Select(p => p.Name)));
                foreach (var waiting in package.SubPackages.Skip(runningAtOnce))
                {
                    var suite = result.SelectSingleNode($"test-suite[@name='{waiting.Name}']");
                    Assert.That(suite?.GetAttribute("result"), Is.EqualTo("Failed"), waiting.Name);
                    Assert.That(suite?.GetAttribute("label"), Is.EqualTo("Cancelled"), waiting.Name);
                }
            });
        }

        [Test]
        public void StopDoesNotThrowWhenRunEndsFirst([Values] bool force)
        {
            var package = CreatePackage(2, 2);

            // RunAndStop fails if the stop throws
            RunAndStop(package, force);

            Assert.That(_assembliesRun, Has.Count.EqualTo(2));
        }

        // An assembly may hang while it's being loaded, before any tests run
        [Test]
        public void ForcedStopWhileCountingTestsTerminatesAgent()
        {
            var package = new TestPackage("test1.dll");
            var leaf = package.SubPackages[0];
            using var counting = new ManualResetEventSlim();
            using var terminated = new ManualResetEventSlim();

            var remoteRunner = Substitute.For<ITestEngineRunner>();
            remoteRunner.CountTestCases(TestFilter.Empty).Returns(_ =>
            {
                counting.Set();
                terminated.Wait(TIMEOUT);
                throw new IOException("Connection closed by agent");
            });
            var agent = Substitute.For<ITestAgent>();
            agent.Id.Returns(Guid.NewGuid());
            agent.CreateRunner(leaf).Returns(remoteRunner);
            _agency.GetAgent(leaf).Returns(agent);
            _agency.TerminateAgent(agent).Returns(_ =>
            {
                terminated.Set();
                return true;
            });

            using (var runner = new MasterTestRunner(_services, package))
            {
                var run = runner.RunAsync(null, TestFilter.Empty);
                Assert.That(counting.Wait(TIMEOUT), "The tests were not counted");

                runner.ForcedStop();

                Assert.That(terminated.IsSet, "The agent was not terminated");
                Assert.That(run.Wait(TIMEOUT), "The run did not end");
                Assert.That(run.Result.SelectSingleNode("test-suite")?.GetAttribute("label"), Is.EqualTo("Cancelled"));
                remoteRunner.DidNotReceive().Run(Arg.Any<ITestEventListener>(), Arg.Any<TestFilter>());
                _agency.Received(1).GetAgent(leaf);
            }
        }

        private XmlNode RunAndStop(TestPackage package, bool force)
        {
            using (var runner = new MasterTestRunner(_services, package))
            {
                var run = runner.RunAsync(null, TestFilter.Empty);
                Assert.That(_running.Wait(TIMEOUT), "The assemblies did not start running");

                if (force)
                    Assert.That(() => runner.ForcedStop(), Throws.Nothing);
                else
                    Assert.That(() => runner.RequestStop(), Throws.Nothing);

                Assert.That(run.Wait(TIMEOUT), "The run did not end");
                return run.Result;
            }
        }

        // The first assemblies to run continue until they are stopped. Any others end at once.
        private TestPackage CreatePackage(int assemblyCount, int runningAtOnce)
        {
            var package = new TestPackage(Enumerable.Range(1, assemblyCount).Select(n => $"test{n}.dll").ToArray());
            _running = new CountdownEvent(runningAtOnce);
            for (int i = 0; i < assemblyCount; i++)
                CreateAgent(package.SubPackages[i], i < runningAtOnce);
            return package;
        }

        private void CreateAgent(TestPackage package, bool runUntilStopped)
        {
            var stopped = new ManualResetEvent(false);
            bool terminated = false;

            var remoteRunner = Substitute.For<ITestEngineRunner>();
            remoteRunner.CountTestCases(TestFilter.Empty).Returns(1);
            remoteRunner.Run(Arg.Any<ITestEventListener>(), TestFilter.Empty).Returns(_ =>
            {
                lock (_assembliesRun)
                    _assembliesRun.Add(package.Name!);

                if (runUntilStopped)
                {
                    _running.Signal();
                    stopped.WaitOne(TIMEOUT);
                }

                if (terminated)
                    throw new IOException("Connection closed by agent");

                return new TestEngineResult(
                    $"<test-suite type='Assembly' id='{package.ID}' name='{package.Name}' result='Passed' testcasecount='1' total='1' passed='1' failed='0' skipped='0' inconclusive='0' asserts='1' />");
            });

            var agent = Substitute.For<ITestAgent>();
            agent.Id.Returns(Guid.NewGuid());
            agent.CreateRunner(package).Returns(remoteRunner);
            _agency.GetAgent(package).Returns(agent);

            // The pause lets the run go on before the engine stops the next assembly
            remoteRunner.When(r => r.RequestStop()).Do(_ =>
            {
                stopped.Set();
                Thread.Sleep(200);
            });
            _agency.TerminateAgent(agent).Returns(_ =>
            {
                terminated = true;
                stopped.Set();
                Thread.Sleep(200);
                return true;
            });
        }
    }
}
