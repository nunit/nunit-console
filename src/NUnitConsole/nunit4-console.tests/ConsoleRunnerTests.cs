// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System;
using System.IO;
using System.Xml;
using NSubstitute;
using NUnit.ConsoleRunner.Options;
using NUnit.Engine;
using NUnit.Engine.Extensibility;
using NUnit.Engine.Services;
using NUnit.Framework;
using NUnit.TextDisplay;

namespace NUnit.ConsoleRunner
{
    internal class ConsoleRunnerTests
    {
        private ITestEngine _testEngine;
        private IResultService _resultService;

        [SetUp]
        public void SetUp()
        {
            _testEngine = Substitute.For<ITestEngine>();
            _resultService = new FakeResultService();

            _testEngine.Services.GetService<IResultService>().Returns(_resultService);
        }

        [TearDown]
        public void TearDown()
        {
            (_resultService as IDisposable)?.Dispose();
            _testEngine.Dispose();
        }

        [Test]
        public void ThrowsNUnitEngineExceptionWhenTestResultsAreNotWriteable()
        {
            ((FakeResultService)_resultService).ThrowsUnauthorizedAccessException = true;

            var consoleRunner = new ConsoleRunner(_testEngine, ConsoleMocks.Options("mock-assembly.dll"), new ColorConsoleWriter());

            var ex = Assert.Throws<NUnitEngineException>(() => { consoleRunner.Execute(); });
            Assert.That(ex, Has.Message.EqualTo("The path specified in --result TestResult.xml could not be written to"));
        }

        [Test]
        public void ThrowsRequiredExtensionExceptionWhenExtensionIsEnabledButNotAvailable()
        {
            var ex = Assert.Throws<RequiredExtensionException>(
                () => new ConsoleRunner(_testEngine, ConsoleMocks.Options("mock-assembly.dll", $"--enable=NUnit.Engine.Listeners.TeamCityEventListener"), new ColorConsoleWriter()));

            Assert.That(ex, Has.Message.EqualTo("Required extension 'NUnit.Engine.Listeners.TeamCityEventListener' is not installed."));
        }

        [TestCase(false, false, false, 0)]
        [TestCase(false, true, false, 1)]
        [TestCase(false, false, true, 0)]
        [TestCase(true, false, true, -6)]
        [TestCase(true, true, true, -6)]
        public void RunReturnsExitCodeForRunTimeout(bool timedOut, bool failed, bool cancelled, int expectedExitCode)
        {
            var runResult = failed || cancelled ? "Failed" : "Passed";
            var testResult = failed ? "Failed" : "Passed";
            var failure = failed ? "<failure><message>Test failed</message></failure>" : string.Empty;
            var label = cancelled ? " label='Cancelled'" : string.Empty;
            var timeout = timedOut ? " timed-out='true'" : string.Empty;

            var doc = new XmlDocument();
            doc.LoadXml($"<test-run result='{runResult}'{label}{timeout} testcasecount='1' total='1' " +
                $"passed='{(failed ? 0 : 1)}' failed='{(failed ? 1 : 0)}' warnings='0' inconclusive='0' skipped='0' " +
                "start-time='2026-01-01 00:00:00Z' end-time='2026-01-01 00:00:01Z' duration='1'>" +
                $"<test-suite type='Assembly' name='mock-assembly.dll' result='{runResult}'{label} runstate='Runnable'>" +
                $"<test-case fullname='Tests.Test' result='{testResult}'>{failure}</test-case>" +
                "</test-suite></test-run>");

            var runner = Substitute.For<ITestRunner>();
            runner.Run(Arg.Any<ITestEventListener>(), Arg.Any<TestFilter>()).Returns(doc.DocumentElement!);
            _testEngine.GetRunner(Arg.Any<TestPackage>()).Returns(runner);
            _testEngine.Services.GetService<ITestFilterService>().GetTestFilterBuilder().GetFilter().Returns(TestFilter.Empty);

            var options = failed && !timedOut
                ? ConsoleMocks.Options("mock-assembly.dll", "--noresult", "--testRunTimeout=60000", "--stoponerror")
                : ConsoleMocks.Options("mock-assembly.dll", "--noresult", "--testRunTimeout=60000");
            var consoleRunner = new ConsoleRunner(_testEngine, options, new ColorConsoleWriter());

            Assert.That(consoleRunner.Execute(), Is.EqualTo(expectedExitCode));
        }

        private const string ONE_TEST =
            "<test-suite type='TestSuite' fullname='A'><test-suite type='TestFixture' fullname='A.Fixture'>" +
            "<test-case fullname='A.Fixture.Test1' result='Passed'/></test-suite></test-suite>";

        [TestCase(ONE_TEST, new string[0], 0)]
        [TestCase(ONE_TEST, new[] { "--test=A.Fixture.Test1" }, 0)]
        [TestCase(ONE_TEST, new[] { "--test=A.Fixture" }, 0)]
        [TestCase(ONE_TEST, new[] { "--test=A" }, 0)]
        [TestCase(ONE_TEST, new[] { "--where=cat==X" }, 0)]
        [TestCase(ONE_TEST, new[] { "--test=A.Fixture.Test1,A.Fixture.Test2" }, 1)]
        [TestCase(ONE_TEST, new[] { "--test=A.Fixture.Test2", "--test=A.Fixture.Test2" }, 1)]
        [TestCase(ONE_TEST, new[] { "--test=a.fixture" }, 1)]
        [TestCase("", new string[0], 0)]
        [TestCase("", new[] { "--where=cat==X" }, 1)]
        [TestCase("", new[] { "--test=A.Fixture.Test1,A.Fixture.Test2" }, 3)]
        public void FindUnselectedTests_ReturnsExpectedWarnings(string tests, string[] filters, int expectedCount)
        {
            var result = ExploreResult(tests);
            var options = ConsoleMocks.Options(["mock-assembly.dll", .. filters]);

            Assert.That(ConsoleRunner.FindUnselectedTests(result, options), Has.Count.EqualTo(expectedCount));
        }

        [Test]
        public void FindUnselectedTests_NamesTheTestThatWasNotFound()
        {
            var options = ConsoleMocks.Options("mock-assembly.dll", "--test=A.Fixture.Test1,A.Fixture.Typo");

            Assert.That(ConsoleRunner.FindUnselectedTests(ExploreResult(ONE_TEST), options),
                Is.EqualTo(["Warning: No tests were selected for name 'A.Fixture.Typo'."]));
        }

        [TestCase(false, 0, new[] { "--test=A.Typo" })]
        [TestCase(false, -7, new[] { "--test=A.Typo", "--fail-on-no-tests" })]
        [TestCase(false, 0, new[] { "--test=Tests.Test", "--fail-on-no-tests" })]
        [TestCase(false, 0, new[] { "--fail-on-no-tests" })]
        [TestCase(true, 1, new[] { "--test=Tests.Test,A.Typo", "--fail-on-no-tests" })]
        public void RunReturnsExitCodeForUnselectedTests(bool failed, int expectedExitCode, string[] args)
        {
            var outcome = failed ? "Failed" : "Passed";
            var failure = failed ? "<failure><message>Test failed</message></failure>" : string.Empty;
            var doc = new XmlDocument();
            doc.LoadXml($"<test-run result='{outcome}' testcasecount='1' total='1' passed='{(failed ? 0 : 1)}' failed='{(failed ? 1 : 0)}' " +
                "warnings='0' inconclusive='0' skipped='0' start-time='2026-01-01 00:00:00Z' end-time='2026-01-01 00:00:01Z' duration='1'>" +
                $"<test-suite type='Assembly' name='mock-assembly.dll' result='{outcome}' runstate='Runnable'>" +
                $"<test-case fullname='Tests.Test' result='{outcome}'>{failure}</test-case></test-suite></test-run>");

            var runner = Substitute.For<ITestRunner>();
            runner.Run(Arg.Any<ITestEventListener>(), Arg.Any<TestFilter>()).Returns(doc.DocumentElement!);
            _testEngine.GetRunner(Arg.Any<TestPackage>()).Returns(runner);
            _testEngine.Services.GetService<ITestFilterService>().GetTestFilterBuilder().GetFilter().Returns(TestFilter.Empty);

            var options = ConsoleMocks.Options(["mock-assembly.dll", "--noresult", .. args]);

            Assert.That(new ConsoleRunner(_testEngine, options, new ColorConsoleWriter()).Execute(), Is.EqualTo(expectedExitCode));
        }

        [Test]
        public void ReportNotRunnableTests_AllRunnable_WritesNothingAndReturnsOK()
        {
            var result = ExploreResult(
                "<test-suite type='TestFixture' fullname='A.Fixture' runstate='Runnable'>" +
                "<test-case fullname='A.Fixture.Test1' runstate='Runnable'/>" +
                "<test-case fullname='A.Fixture.Test2' runstate='Ignored'/>" +
                "</test-suite>");
            var writer = new StringWriter();

            Assert.That(ConsoleRunner.ReportNotRunnableTests(result, writer), Is.EqualTo(ConsoleRunner.OK));
            Assert.That(writer.ToString(), Is.Empty);
        }

        [Test]
        public void ReportNotRunnableTests_TestCaseSourceThrew_ReportsReasonAndStackTrace()
        {
            var result = ExploreResult(
                "<test-suite type='TestFixture' fullname='Repro.SourceCases' runstate='Runnable'>" +
                "<test-case fullname='Repro.SourceCases.Control' runstate='Runnable'/>" +
                "<test-case fullname='Repro.SourceCases.SourceCase' runstate='NotRunnable'><properties>" +
                "<property name='_SKIPREASON' value='System.InvalidOperationException : Problem!'/>" +
                "<property name='_PROVIDERSTACKTRACE' value='   at Repro.SourceCases.Source()&#13;&#10;   at Somewhere.Else()'/>" +
                "</properties></test-case>" +
                "</test-suite>");
            var writer = new StringWriter();

            Assert.That(ConsoleRunner.ReportNotRunnableTests(result, writer), Is.EqualTo(1));

            var output = writer.ToString();
            Assert.That(output, Does.Contain("Tests Not Runnable"));
            Assert.That(output, Does.Contain("1) Repro.SourceCases.SourceCase"));
            Assert.That(output, Does.Contain("System.InvalidOperationException : Problem!"));
            Assert.That(output, Does.Contain("at Repro.SourceCases.Source()"));
            Assert.That(output, Does.Contain("at Somewhere.Else()"));
            Assert.That(output, Does.Not.Contain("Repro.SourceCases.Control"));
        }

        [Test]
        public void ReportNotRunnableTests_ReturnsNumberOfNotRunnableTestCases()
        {
            var result = ExploreResult(
                "<test-suite type='TestFixture' fullname='A.Fixture' runstate='Runnable'>" +
                "<test-case fullname='A.Fixture.Bad1' runstate='NotRunnable'/>" +
                "<test-suite type='ParameterizedMethod' fullname='A.Fixture.Bad2' runstate='NotRunnable'/>" +
                "<test-case fullname='A.Fixture.Bad3' runstate='NotRunnable'/>" +
                "</test-suite>");

            Assert.That(ConsoleRunner.ReportNotRunnableTests(result, new StringWriter()), Is.EqualTo(3));
        }

        [Test]
        public void ReportNotRunnableTests_NotRunnableFixture_ReportsFixtureOnlyAndReturnsInvalidTestFixture()
        {
            var result = ExploreResult(
                "<test-suite type='TestFixture' fullname='A.BadFixture' runstate='NotRunnable'>" +
                "<properties><property name='_SKIPREASON' value='No suitable constructor was found'/></properties>" +
                "<test-case fullname='A.BadFixture.Test' runstate='NotRunnable'/>" +
                "</test-suite>" +
                "<test-suite type='TestFixture' fullname='A.Fixture' runstate='Runnable'>" +
                "<test-case fullname='A.Fixture.Bad' runstate='NotRunnable'/>" +
                "</test-suite>");
            var writer = new StringWriter();

            Assert.That(ConsoleRunner.ReportNotRunnableTests(result, writer), Is.EqualTo(ConsoleRunner.INVALID_TEST_FIXTURE));

            var output = writer.ToString();
            Assert.That(output, Does.Contain("1) A.BadFixture"));
            Assert.That(output, Does.Contain("No suitable constructor was found"));
            Assert.That(output, Does.Contain("2) A.Fixture.Bad"));
            Assert.That(output, Does.Not.Contain("A.BadFixture.Test"));
        }

        [Test]
        public void ReportNotRunnableTests_NotRunnableAssembly_ReturnsInvalidAssembly()
        {
            var result = ExploreResult(
                "<test-suite type='Assembly' fullname='bad.dll' runstate='NotRunnable'/>",
                wrapInAssembly: false);

            Assert.That(ConsoleRunner.ReportNotRunnableTests(result, new StringWriter()), Is.EqualTo(ConsoleRunner.INVALID_ASSEMBLY));
        }

        [Test]
        public void ReportNotRunnableTests_ManyNotRunnable_ReturnCodeIsCapped()
        {
            var cases = new System.Text.StringBuilder();
            for (int i = 0; i < 150; i++)
                cases.Append($"<test-case fullname='A.Fixture.Bad{i}' runstate='NotRunnable'/>");
            var result = ExploreResult($"<test-suite type='TestFixture' fullname='A.Fixture' runstate='Runnable'>{cases}</test-suite>");

            Assert.That(ConsoleRunner.ReportNotRunnableTests(result, new StringWriter()), Is.EqualTo(100));
        }

        private static XmlElement ExploreResult(string content, bool wrapInAssembly = true)
        {
            if (wrapInAssembly)
                content = $"<test-suite type='Assembly' fullname='tests.dll' runstate='Runnable'>{content}</test-suite>";

            var doc = new XmlDocument();
            doc.LoadXml($"<test-run>{content}</test-run>");
            return doc.DocumentElement!;
        }
    }

    internal class FakeResultService : Service, IResultService
    {
        public bool ThrowsUnauthorizedAccessException;

        public string[] Formats
        {
            get
            {
                return new[] { "nunit3" };
            }
        }

        public IResultWriter GetResultWriter(string format, params object?[]? args)
        {
            return new FakeResultWriter(this);
        }
    }

    internal class FakeResultWriter : IResultWriter
    {
        private FakeResultService _service;

        public FakeResultWriter(FakeResultService service)
        {
            _service = service;
        }

        public void CheckWritability(string outputPath)
        {
            if (_service.ThrowsUnauthorizedAccessException)
                throw new UnauthorizedAccessException();
        }

        public void WriteResultFile(XmlNode resultNode, string outputPath)
        {
            throw new System.NotImplementedException();
        }

        public void WriteResultFile(XmlNode resultNode, TextWriter writer)
        {
            throw new System.NotImplementedException();
        }
    }
}
