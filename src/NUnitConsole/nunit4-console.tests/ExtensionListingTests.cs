// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using NSubstitute;
using NUnit.Engine;
using NUnit.Engine.Extensibility;
using NUnit.Framework;

namespace NUnit.ConsoleRunner
{
    /// <summary>
    /// The console lists the engine's extensions, which it gets from the engine,
    /// together with extensions hosted by agents, such as framework drivers, which
    /// it finds itself the way an agent does, using the extension points of
    /// nunit.agent.core. Here the test assembly usually stands in for it, declaring the
    /// agent's extension point, and a fake extension package beside the test output
    /// holds a fake driver factory. The engine finds that factory too, but without
    /// an extension point, so it reports it as Unknown.
    /// </summary>
    [NonParallelizable]
    public class ExtensionListingTests
    {
        private const string AGENT_DRIVER_POINT = "/NUnit/Agent/FrameworkDrivers";
        private const string ENGINE_POINT = "/NUnit/Engine/ResultWriters";
        private const string FAKE_DRIVER = "NUnit.Engine.Fakes.FakeFrameworkDriverExtension";

#if NETFRAMEWORK
        private const string FAKES_DIR = "net462";
#else
        private const string FAKES_DIR = "netstandard2.0";
#endif

        private static readonly Assembly TEST_ASSEMBLY = typeof(ExtensionListingTests).Assembly;
        private static readonly string TEST_DIRECTORY = Path.GetDirectoryName(TEST_ASSEMBLY.Location)!;
        private static readonly string FAKE_PACKAGE = Path.Combine(TEST_DIRECTORY, "NUnit.Extension.FakeAgentDriver");
        private static readonly string FAKES_PATH = Path.GetFullPath(Path.Combine(TEST_DIRECTORY, "..", "fakes", FAKES_DIR, "FakeExtensions.dll"));

        private IExtensionService _engineService = null!;

        private string _extensionDirectory = null!;

        [SetUp]
        public void CreateFakeExtensions()
        {
            Assert.That(FAKES_PATH, Does.Exist, "Fake extensions not found");

            // The package the search from the engine finds
            var tools = Path.Combine(FAKE_PACKAGE, "tools");
            Directory.CreateDirectory(tools);
            File.WriteAllText(Path.Combine(tools, "fake-agent-driver.addins"), FAKES_PATH);

            // A directory that is searched only when it's named as an extension directory
            _extensionDirectory = Path.Combine(Path.GetTempPath(), "nunit-extension-listing-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_extensionDirectory);
            File.WriteAllText(Path.Combine(_extensionDirectory, "fake-agent-driver.addins"), FAKES_PATH);
        }

        [TearDown]
        public void RemoveFakeExtensions()
        {
            if (Directory.Exists(FAKE_PACKAGE))
                Directory.Delete(FAKE_PACKAGE, true);
            Directory.Delete(_extensionDirectory, true);
        }

        [SetUp]
        public void CreateEngineService()
        {
            var unknownDriver = new ExtensionInfo
            {
                TypeName = FAKE_DRIVER,
                AssemblyPath = FAKES_PATH,
                Status = ExtensionInfoStatus.Unknown,
                Properties = new Dictionary<string, IReadOnlyList<string>>(),
            };

            _engineService = Substitute.For<IExtensionService>();
            _engineService.ExtensionPoints.Returns(new[] { new ExtensionPointInfo { Path = ENGINE_POINT } });
            _engineService.Extensions.Returns(new[] { unknownDriver });
        }

        private ExtensionListing ListWithAgentCore() => new ExtensionListing(_engineService, TEST_ASSEMBLY);

        [Test]
        public void EngineExtensionPointsAreListed()
        {
            Assert.That(ListWithAgentCore().ExtensionPoints.Select(ep => ep.Path), Does.Contain(ENGINE_POINT));
        }

        [Test]
        public void AgentExtensionPointIsListedWithItsExtensions()
        {
            var point = ListWithAgentCore().ExtensionPoints.SingleOrDefault(ep => ep.Path == AGENT_DRIVER_POINT);

            Assert.That(point, Is.Not.Null, "Agent extension point not listed");
            Assert.That(point!.Extensions.Select(e => e.TypeName), Does.Contain(FAKE_DRIVER));
        }

        [Test]
        public void DriverExtensionIsListedOnceAndNotAsUnknown()
        {
            var listed = ListWithAgentCore().Extensions.Where(e => e.TypeName == FAKE_DRIVER).ToList();

            Assert.That(listed, Has.Count.EqualTo(1));
            Assert.That(listed[0].Path, Is.EqualTo(AGENT_DRIVER_POINT));
            Assert.That(listed[0].Status, Is.Not.EqualTo(ExtensionInfoStatus.Unknown));
        }

        [Test]
        public void ListingDoesNotCreateDriverFactories()
        {
            var listed = ListWithAgentCore().Extensions.Single(e => e.TypeName == FAKE_DRIVER);

            Assert.That(listed.Status, Is.EqualTo(ExtensionInfoStatus.Unloaded));
        }

        [Test]
        public void AgentCoreIsTheHostOfDrivers()
        {
            // Any assembly but the entry assembly, which is the default
            var agentCore = typeof(IExtensionService).Assembly;

            var manager = ExtensionListing.CreateExtensionManager(agentCore);

            Assert.That(manager.HostAssembly, Is.SameAs(agentCore));
        }

        [Test]
        public void DriverInAnExtensionDirectoryIsListedUnderTheAgentPoint()
        {
            Directory.Delete(FAKE_PACKAGE, true);

            var listing = new ExtensionListing(_engineService, TEST_ASSEMBLY, extensionDirectories: new[] { _extensionDirectory });

            var listed = listing.Extensions.Where(e => e.TypeName == FAKE_DRIVER).ToList();
            Assert.That(listed, Has.Count.EqualTo(1));
            Assert.That(listed[0].Path, Is.EqualTo(AGENT_DRIVER_POINT));
        }

        [Test]
        public void DisabledDriverIsListedAsDisabled()
        {
            var listing = new ExtensionListing(_engineService, TEST_ASSEMBLY, disabledExtensions: new[] { FAKE_DRIVER });

            var listed = listing.Extensions.Single(e => e.TypeName == FAKE_DRIVER);
            Assert.That(listed.Enabled, Is.False);
        }

        [Test]
        public void DisablingWinsOverEnabling()
        {
            // The console applies --enable before --disable, as the agent does.
            var listing = new ExtensionListing(
                _engineService, TEST_ASSEMBLY, enabledExtensions: new[] { FAKE_DRIVER }, disabledExtensions: new[] { FAKE_DRIVER });

            var listed = listing.Extensions.Single(e => e.TypeName == FAKE_DRIVER);
            Assert.That(listed.Enabled, Is.False);
        }

#if !NETFRAMEWORK
        [Test]
        public void DriverForDotNetFrameworkOnlyIsListed()
        {
            // The .NET console can't load it, but a .NET Framework agent can. The
            // engine leaves it out altogether.
            UseFakes(NETFX_FAKES_PATH);
            _engineService.Extensions.Returns(Array.Empty<ExtensionInfo>());

            var listed = ListWithAgentCore().Extensions.Where(e => e.TypeName == FAKE_DRIVER).ToList();

            Assert.That(listed, Has.Count.EqualTo(1));
            Assert.That(listed[0].Path, Is.EqualTo(AGENT_DRIVER_POINT));
            Assert.That(listed[0].AssemblyPath, Is.EqualTo(NETFX_FAKES_PATH));
        }

        [Test]
        public void DriverWithSeveralBuildsIsListedOnce()
        {
            // The engine reports the build it can load, which may not be the one listed.
            UseFakes(NETFX_FAKES_PATH, FAKES_PATH);

            var listed = ListWithAgentCore().Extensions.Where(e => e.TypeName == FAKE_DRIVER).ToList();

            Assert.That(listed, Has.Count.EqualTo(1));
            Assert.That(listed[0].Path, Is.EqualTo(AGENT_DRIVER_POINT));
        }

        private static readonly string NETFX_FAKES_PATH = FAKES_PATH.Replace(FAKES_DIR, "net462");

        private static void UseFakes(params string[] paths) =>
            File.WriteAllLines(Path.Combine(FAKE_PACKAGE, "tools", "fake-agent-driver.addins"), paths);
#endif

        [Test]
        public void DriverIsListedWhenNoAgentIsInstalled()
        {
            // The engine service has no agent launchers. Tests run in-process can still use drivers.
            var listing = new ExtensionListing(_engineService, [], [], []);

            var listed = listing.Extensions.Where(e => e.TypeName == FAKE_DRIVER).ToList();

            Assert.That(listing.ExtensionPoints.Select(ep => ep.Path), Does.Contain(AGENT_DRIVER_POINT));
            Assert.That(listed, Has.Count.EqualTo(1));
            Assert.That(listed[0].Path, Is.EqualTo(AGENT_DRIVER_POINT));
        }
    }
}
