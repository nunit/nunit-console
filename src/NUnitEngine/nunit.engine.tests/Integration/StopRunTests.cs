// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Xml;
using NUnit.Common;
using NUnit.Engine.Services;
using NUnit.Framework;

namespace NUnit.Engine.Integration
{
    /// <summary>
    /// Stops real runs of hanging-assembly in a real agent process (Net462
    /// or Net10, matching the runtime these tests are built for),
    /// through the full stack: engine, TCP transport and agent. Every wait
    /// is bounded, so a stop that doesn't work fails the test instead of
    /// hanging the build.
    /// </summary>
    [Category("Integration")]
    [NonParallelizable]
    public class StopRunTests
    {
        private const int WAIT_TIMEOUT = 60000;

        private TestEngine _engine = null!;

        [SetUp]
        public void CreateEngine()
        {
            _engine = new TestEngine { InternalTraceLevel = InternalTraceLevel.Off };

            // Initializing installs the extensions, including the Net10 agent
            // staged beside this assembly.
            _engine.Initialize();
        }

        [TearDown]
        public void DisposeEngine()
        {
            _engine.Dispose();
        }

        [Test]
        public void ForcedStopEndsHungTestAndReportsItCancelled()
        {
            var events = new EventCollector();

            using (var runner = CreateRunner())
            {
                var run = runner.RunAsync(events, CategoryFilter("Hangs"));
                Assert.That(events.WaitFor("start-test", "Hangs", WAIT_TIMEOUT), () => "The hanging test did not start. " + Describe(events, run));

                runner.ForcedStop();

                Assert.That(run.Wait(WAIT_TIMEOUT), "The run did not end after ForcedStop");

                var assembly = run.Result.SelectSingleNode("test-suite[@type='Assembly']");
                Assert.That(assembly, Is.Not.Null, run.Result.OuterXml);
                Assert.That(assembly!.GetAttribute("label"), Is.EqualTo("Cancelled"), assembly.OuterXml);
                Assert.That(assembly.SelectSingleNode("failure/message")?.InnerText, Does.Contain("forcibly stopped"));

                var hung = events.FindLast("test-case", "Hangs");
                Assert.That(hung, Is.Not.Null, "No completion event was sent for the hung test");
                Assert.That(hung!.GetAttribute("label"), Is.EqualTo("Cancelled"));
                Assert.That(events.Names[events.Names.Count - 1], Is.EqualTo("test-run"));
            }
        }

        [Test]
        public void RequestStopEndsRunEarlyWithoutKillingTheAgent()
        {
            var events = new EventCollector();
            var stopwatch = Stopwatch.StartNew();

            using (var runner = CreateRunner())
            {
                var run = runner.RunAsync(events, CategoryFilter("Slow"));
                Assert.That(events.WaitFor("test-case", "Slow(1)", WAIT_TIMEOUT), () => "The first slow test did not finish. " + Describe(events, run));

                runner.RequestStop();

                Assert.That(run.Wait(WAIT_TIMEOUT), "The run did not end after RequestStop");

                Assert.That(events.Count("test-case"), Is.LessThan(10), "RequestStop did not end the run early");
                var assembly = run.Result.SelectSingleNode("test-suite[@type='Assembly']");
                Assert.That(assembly, Is.Not.Null, run.Result.OuterXml);
                Assert.That(assembly!.SelectSingleNode("failure/message")?.InnerText ?? string.Empty,
                    Does.Not.Contain("forcibly stopped"), "The agent was killed");
            }
        }

#if !NETFRAMEWORK
        [Test]
        public void StoppedInProcessRunDoesNotAffectTheNextRun()
        {
            var events = new EventCollector();
            using var runner = CreateRunner(true);
            var filter = CategoryFilter("Slow");
            runner.Explore(filter);

            var run = runner.RunAsync(events, filter);
            Assert.That(events.WaitFor("test-case", "Slow(1)", WAIT_TIMEOUT), () => Describe(events, run));
            runner.RequestStop();
            Assert.That(run.Wait(WAIT_TIMEOUT), "The in-process run did not finish");
            Assert.That(events.Count("test-case"), Is.LessThan(10));

            var nextFilter = new TestFilter("<filter><test>NUnit.TestData.SlowFixture.Slow(1)</test></filter>");
            var explored = runner.Explore(nextFilter);
            var result = runner.Run(null, nextFilter);
            Assert.That(result.GetAttribute("passed"), Is.EqualTo("1"));
            Assert.That(result.SelectSingleNode("//test-case")!.GetAttribute("id"),
                Is.EqualTo(explored.SelectSingleNode("//test-case")!.GetAttribute("id")));
        }
#endif

        private ITestRunner CreateRunner(bool inProcess = false)
        {
            // Each build of these tests stages the agent for its own runtime.
#if NETFRAMEWORK
            const string runtimeDir = "net462";
#else
            const string runtimeDir = "net10.0";
#endif
            var path = Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory, $"../testdata/{runtimeDir}/hanging-assembly.dll"));
            Assert.That(File.Exists(path), Is.True, $"Test data not found: {path}");

            var package = new TestPackage(path);
            if (inProcess)
                package.AddSetting(SettingDefinitions.RequestedAgentName.WithValue("InProcessAgent"), true);
            return _engine.GetRunner(package);
        }

        // Describes what the run did, for failure messages.
        private static string Describe(EventCollector events, ITestRun run)
        {
            string description = "Events: " + string.Join(", ", events.Names);
            if (run.Wait(0))
                description += Environment.NewLine + "Result: " + run.Result.OuterXml;
            return description;
        }

        private static TestFilter CategoryFilter(string category) =>
            new TestFilter($"<filter><cat>{category}</cat></filter>");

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

            public int Count(string name)
            {
                lock (_events)
                    return _events.FindAll(e => e.Name == name).Count;
            }

            public XmlNode? FindLast(string name, string testName)
            {
                lock (_events)
                    return _events.FindLast(e => e.Name == name && e.GetAttribute("name") == testName);
            }

            public bool WaitFor(string name, string testName, int timeout) =>
                SpinWait.SpinUntil(() => FindLast(name, testName) is not null, timeout);

            public void OnTestEvent(string report)
            {
                var node = XmlHelper.CreateXmlNode(report);
                lock (_events)
                    _events.Add(node);
            }
        }
    }
}
