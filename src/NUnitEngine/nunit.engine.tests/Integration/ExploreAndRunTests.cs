// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System.IO;
using System.Linq;
using System.Xml;
using NUnit.Common;
using NUnit.Framework;

namespace NUnit.Engine.Integration
{
    /// <summary>Verifies exploration filters and test identity across engine operations.</summary>
    [Category("Integration")]
    [NonParallelizable]
    public class ExploreAndRunTests
    {
        private const string FirstTest = "NUnit.TestData.Assemblies.MockTestFixture.TestWithDescription";
        private const string SecondTest = "NUnit.TestData.Singletons.OneTestCase.TestCase";
        private const string SlowTest = "NUnit.TestData.SlowFixture.Slow(1)";

        private static string AssemblyPath(string name)
        {
#if NETFRAMEWORK
            const string runtimeDir = "net462";
#else
            const string runtimeDir = "net10.0";
#endif
            return Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory,
                $"../testdata/{runtimeDir}/{name}.dll"));
        }

        private static TestFilter SelectTest(string name) => new TestFilter($"<filter><test>{name}</test></filter>");

        private static string[] Names(XmlNode result) => result.SelectNodes("//test-case")!
            .Cast<XmlNode>().Select(node => node.GetAttribute("fullname")!).ToArray();

        [TestCase(false)]
        [TestCase(true)]
        public void ExploreUsesTheCurrentFilter(bool inProcess)
        {
            var package = new TestPackage(AssemblyPath("mock-assembly"));
            if (inProcess)
                package.AddSetting(SettingDefinitions.RequestedAgentName.WithValue("InProcessAgent"), true);

            using var engine = new TestEngine { InternalTraceLevel = InternalTraceLevel.Off };
            using var runner = engine.GetRunner(package);
            runner.Load();
            Assert.That(Names(runner.Explore(SelectTest(FirstTest))), Is.EqualTo(new[] { FirstTest }));
            Assert.That(Names(runner.Explore(SelectTest(SecondTest))), Is.EqualTo(new[] { SecondTest }));
            Assert.That(Names(runner.Explore(TestFilter.Empty)), Does.Contain(FirstTest).And.Contain(SecondTest));
            Assert.That(Names(runner.Explore(SelectTest(FirstTest))), Is.EqualTo(new[] { FirstTest }));
        }

        [TestCase(false, false, 1)]
        [TestCase(true, false, 1)]
        [TestCase(true, false, 2)]
        [TestCase(true, true, 1)]
        [TestCase(true, true, 2)]
        public void InProcessExploreAndRepeatedRunUseTheSameIds(bool multiple, bool mixed, int maxAgents)
        {
            var package = multiple
                ? new TestPackage(AssemblyPath("mock-assembly"), AssemblyPath("hanging-assembly"))
                : new TestPackage(AssemblyPath("mock-assembly"));
            package.AddSetting(SettingDefinitions.RequestedAgentName.WithValue("InProcessAgent"), true);
            package.AddSetting(SettingDefinitions.MaxAgents.WithValue(maxAgents), false);
            if (mixed)
            {
                package.SubPackages[1].Settings.Remove(SettingDefinitions.RequestedAgentName);
                package.SubPackages[1].AddSetting(SettingDefinitions.RequestedAgentType.WithValue("LocalProcess"), false);
            }

            using var engine = new TestEngine { InternalTraceLevel = InternalTraceLevel.Off };
            using var runner = engine.GetRunner(package);
            var filter = multiple
                ? new TestFilter($"<filter><or><test>{FirstTest}</test><test>{SlowTest}</test></or></filter>")
                : SelectTest(FirstTest);
            var explored = runner.Explore(filter);
            Assert.That(Names(explored), Is.EquivalentTo(multiple ? new[] { FirstTest, SlowTest } : new[] { FirstTest }));
            var exploredId = Id(explored, FirstTest);
            Assert.That(exploredId, Is.Not.Null.And.Not.Empty);
            string? previousLocalProcess = null;
            for (int i = 0; i < 2; i++)
            {
                var result = runner.Run(null, filter);
                Assert.That(result.GetAttribute("passed"), Is.EqualTo(multiple ? "2" : "1"), result.OuterXml);
                Assert.That(Id(result, FirstTest), Is.EqualTo(exploredId));
                if (multiple)
                    Assert.That(Id(result, SlowTest), Is.EqualTo(Id(explored, SlowTest)));
                if (mixed)
                {
                    var localProcess = result.SelectSingleNode("//test-suite[@type='Assembly' and @name='hanging-assembly.dll']/properties/property[@name='_PID']")!
                        .GetAttribute("value");
                    Assert.That(localProcess, Is.Not.Null.And.Not.Empty);
                    Assert.That(localProcess, Is.Not.EqualTo(previousLocalProcess), "The local agent was reused");
                    previousLocalProcess = localProcess;
                }
            }
        }

        private static string? Id(XmlNode result, string name) =>
            result.SelectSingleNode($"//test-case[@fullname='{name}']")?.GetAttribute("id");
    }
}
