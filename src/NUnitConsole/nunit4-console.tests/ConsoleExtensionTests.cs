// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Versioning;
using System.Text;
using NSubstitute;
using NUnit.ConsoleRunner.Options;
using NUnit.Engine;
using NUnit.Framework;
using NUnit.TextDisplay;

namespace NUnit.ConsoleRunner
{
    /// <summary>
    /// The console lists, enables and disables extensions through the plain
    /// data types that IExtensionService returns (nunit/nunit-console#1980).
    /// </summary>
    internal class ConsoleExtensionTests
    {
        private const string LISTENERS_PATH = "/NUnit/Engine/TypeExtensions/ITestEventListener";
        private const string LISTENER = "Some.Company.FakeListener";
        private const string UNKNOWN = "Some.Company.UnknownExtension";
        private const string ASSEMBLY_PATH = @"C:\extensions\Some.Company.Extensions.dll";

        private ITestEngine _testEngine = null!;
        private IExtensionService _extensionService = null!;

        [SetUp]
        public void SetUp()
        {
            var listener = new ExtensionInfo
            {
                TypeName = LISTENER,
                Path = LISTENERS_PATH,
                Enabled = false,
                Status = ExtensionInfoStatus.Loaded,
                AssemblyPath = ASSEMBLY_PATH,
                AssemblyVersion = new Version(1, 2, 3),
                AssemblyTargetFramework = new FrameworkName(".NETCoreApp,Version=v10.0"),
                Properties = new Dictionary<string, IReadOnlyList<string>>
                {
                    ["Format"] = new[] { "plain", "fancy" },
                },
            };

            var unknown = new ExtensionInfo
            {
                TypeName = UNKNOWN,
                Path = "/Some/Unknown/Path",
                Enabled = true,
                Status = ExtensionInfoStatus.Unknown,
                AssemblyPath = ASSEMBLY_PATH,
                AssemblyVersion = new Version(1, 2, 3),
                AssemblyTargetFramework = new FrameworkName(".NETFramework,Version=v4.6.2"),
            };

            var point = new ExtensionPointInfo
            {
                Path = LISTENERS_PATH,
                TypeName = typeof(ITestEventListener).FullName!,
                Extensions = new[] { listener },
            };

            _extensionService = Substitute.For<IExtensionService>();
            _extensionService.ExtensionPoints.Returns(new[] { point });
            _extensionService.Extensions.Returns(new[] { listener, unknown });

            _testEngine = Substitute.For<ITestEngine>();
            _testEngine.Services.GetService<IExtensionService>().Returns(_extensionService);
        }

        [TearDown]
        public void TearDown()
        {
            _testEngine.Dispose();
        }

        [Test]
        public void EnableTurnsOnAnInstalledExtension()
        {
            _ = new ConsoleRunner(_testEngine, ConsoleMocks.Options("mock-assembly.dll", $"--enable={LISTENER}"), new ColorConsoleWriter());

            _extensionService.Received().EnableExtension(LISTENER, true);
        }

        [Test]
        public void EnableThrowsForAnExtensionThatIsNotInstalled()
        {
            Assert.That(
                () => new ConsoleRunner(_testEngine, ConsoleMocks.Options("mock-assembly.dll", "--enable=Not.Installed"), new ColorConsoleWriter()),
                Throws.TypeOf<RequiredExtensionException>());
        }

        [Test]
        public void DisableTurnsOffAnInstalledExtension()
        {
            _ = new ConsoleRunner(_testEngine, ConsoleMocks.Options("mock-assembly.dll", $"--disable={LISTENER}"), new ColorConsoleWriter());

            _extensionService.Received().EnableExtension(LISTENER, false);
        }

        [Test]
        public void DisablePassesOnAnExtensionTheConsoleDoesNotList()
        {
            // The console can't always list the extensions agents host. The engine
            // passes the request on to agents.
            _ = new ConsoleRunner(_testEngine, ConsoleMocks.Options("mock-assembly.dll", "--disable=Not.Listed"), new ColorConsoleWriter());

            _extensionService.Received().EnableExtension("Not.Listed", false);
        }

        [Test]
        public void ListExtensionsShowsEachExtensionPointWithItsExtensions()
        {
            string output = ListExtensions();

            Assert.That(output, Does.Contain("Extension Point: " + LISTENERS_PATH));
            Assert.That(output, Does.Contain($"Extension: {LISTENER} 1.2.3"));
            Assert.That(output, Does.Contain("Status: Loaded, Disabled"));
            Assert.That(output, Does.Contain("Runtime: .NETCoreApp,Version=v10.0"));
            Assert.That(output, Does.Contain("Path: " + ASSEMBLY_PATH));
            Assert.That(output, Does.Contain("Properties -"));
            Assert.That(output, Does.Contain("Format: plain fancy"));
        }

        [Test]
        public void ListExtensionsShowsUnknownExtensionsSeparately()
        {
            string output = ListExtensions();

            int unknownSection = output.IndexOf("Unknown Extensions", StringComparison.Ordinal);
            Assert.That(unknownSection, Is.GreaterThan(0), "No Unknown Extensions section");
            Assert.That(output.IndexOf($"Extension: {UNKNOWN} 1.2.3", StringComparison.Ordinal), Is.GreaterThan(unknownSection));
            Assert.That(output, Does.Contain("Status: Unknown, Enabled"));
        }

        [Test]
        public void ListExtensionsShowsTheErrorUnderTheStatus()
        {
            var rejected = new ExtensionInfo
            {
                TypeName = LISTENER,
                Path = LISTENERS_PATH,
                Enabled = false,
                Status = ExtensionInfoStatus.Error,
                Error = "Made for an earlier version",
                AssemblyPath = ASSEMBLY_PATH,
            };
            _extensionService.ExtensionPoints.Returns(new[] { new ExtensionPointInfo { Path = LISTENERS_PATH, Extensions = new[] { rejected } } });
            _extensionService.Extensions.Returns(new[] { rejected });

            string output = ListExtensions();

            Assert.That(output, Does.Match(@"Status: Error, Disabled\r?\n {8}Error: Made for an earlier version\r?\n {8}Runtime: "));
        }

        [Test]
        public void ListExtensionsShowsNoErrorLineWithoutAnError()
        {
            Assert.That(ListExtensions(), Does.Not.Contain("Error:"));
        }

        private string ListExtensions()
        {
            var sb = new StringBuilder();
            var writer = new ExtendedTextWrapper(new StringWriter(sb));
            var runner = new ConsoleRunner(_testEngine, ConsoleMocks.Options("--list-extensions", "--noresult"), writer);

            int result = runner.Execute();

            Assert.That(result, Is.EqualTo(ConsoleRunner.OK), sb.ToString());
            return sb.ToString();
        }
    }
}
