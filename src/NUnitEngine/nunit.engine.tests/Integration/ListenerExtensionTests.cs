// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System;
using System.IO;
using System.Linq;
using NUnit.Framework;

namespace NUnit.Engine.Integration
{
    /// <summary>
    /// Runs mock-assembly in a real agent process with the fake extensions
    /// installed from an added extension directory, and checks that the
    /// V4 listener extension receives the events of the run.
    /// </summary>
    [Category("Integration")]
    [NonParallelizable]
    public class ListenerExtensionTests
    {
        // Each build of these tests loads the fakes and runs mock-assembly for its own runtime.
#if NETFRAMEWORK
        private const string FakesDir = "net462";
        private const string RuntimeDir = "net462";
#else
        private const string FakesDir = "netstandard2.0";
        private const string RuntimeDir = "net10.0";
#endif

        private TestEngine _engine = null!;

        [SetUp]
        public void CreateEngine()
        {
            var fakes = Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory, $"../fakes/{FakesDir}"));
            Assert.That(File.Exists(Path.Combine(fakes, "FakeExtensions.dll")), Is.True, $"Fake extensions not found: {fakes}");

            _engine = new TestEngine { InternalTraceLevel = InternalTraceLevel.Off };
            _engine.ExtensionDirectories.Add(fakes);
            _engine.Initialize();
        }

        [TearDown]
        public void DisposeEngine()
        {
            _engine.Dispose();
        }

        [Test]
        public void ListenerExtensionIsInstalledAndEnabled()
        {
            var listeners = _engine.Services.GetService<IExtensionService>().Extensions
                .Where(n => n.Path == "/NUnit/Engine/TestEventListeners")
                .ToDictionary(n => n.TypeName);

            Assert.That(listeners, Contains.Key("NUnit.Engine.Fakes.FakeEventListenerExtension"));
            Assert.That(listeners["NUnit.Engine.Fakes.FakeEventListenerExtension"].Enabled, Is.True);
            Assert.That(listeners, Contains.Key("NUnit.Engine.Fakes.FakeDisabledExtension"));
            Assert.That(listeners["NUnit.Engine.Fakes.FakeDisabledExtension"].Enabled, Is.False);
        }

        [Test]
        public void ListenerExtensionReceivesStartTestCaseAndEndEvents()
        {
            var path = Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory, $"../testdata/{RuntimeDir}/mock-assembly.dll"));
            Assert.That(File.Exists(path), Is.True, $"Test data not found: {path}");

            var output = new StringWriter();
            var saved = Console.Out;
            Console.SetOut(output);
            try
            {
                using (var runner = _engine.GetRunner(new TestPackage(path)))
                    runner.Run(null, TestFilter.Empty);
            }
            finally
            {
                Console.SetOut(saved);
            }

            var lines = output.ToString()
                .Split(new[] { Environment.NewLine }, StringSplitOptions.RemoveEmptyEntries)
                .Where(l => l.StartsWith("EventListener: ", StringComparison.Ordinal))
                .ToArray();

            Assert.That(lines, Is.Not.Empty, "The listener extension received no events");
            Assert.That(lines.First(), Does.StartWith("EventListener: <start-run"));
            Assert.That(lines, Has.Some.StartsWith("EventListener: <test-case"));
            Assert.That(lines.Last(), Does.StartWith("EventListener: <test-run"));
        }
    }
}
