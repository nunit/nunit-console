// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System.IO;
using System.Linq;
using System.Xml;
using NUnit.Common;
using NUnit.Framework;

namespace NUnit.Engine.Integration
{
    /// <summary>Checks the selected test names through the real engine and framework.</summary>
    [Category("Integration")]
    [NonParallelizable]
    public class MultipleTestSelectionTests
    {
        private const string FirstTest = "NUnit.TestData.Assemblies.MockTestFixture.TestWithDescription";
        private const string SecondTest = "NUnit.TestData.Singletons.OneTestCase.TestCase";

        [TestCase(false)]
        [TestCase(true)]
        public void MultipleNamesAreAlternativesAndWhereNarrowsSelection(bool useWhere)
        {
#if NETFRAMEWORK
            const string runtimeDir = "net462";
#else
            const string runtimeDir = "net10.0";
#endif
            string assembly = Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory,
                $"../testdata/{runtimeDir}/mock-assembly.dll"));
            var builder = new TestFilterBuilder();
            builder.AddTest(FirstTest);
            builder.AddTest(SecondTest);
            if (useWhere)
                builder.SelectWhere("cat == FixtureCategory");

            var expected = useWhere ? new[] { FirstTest } : new[] { FirstTest, SecondTest };
            using var engine = new TestEngine { InternalTraceLevel = InternalTraceLevel.Off };
            using var runner = engine.GetRunner(new TestPackage(assembly));
            TestFilter filter = builder.GetFilter();
            var result = runner.Run(null, filter);
            var names = result.SelectNodes("//test-case")!.Cast<XmlNode>().Select(node => node.GetAttribute("fullname"));

            Assert.That(names, Is.EquivalentTo(expected));
            Assert.That(result.GetAttribute("passed"), Is.EqualTo(expected.Length.ToString()));
        }
    }
}
