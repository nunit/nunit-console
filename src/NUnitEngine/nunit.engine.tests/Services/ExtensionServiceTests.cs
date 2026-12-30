// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System;
using System.IO;
using System.Linq;
using NSubstitute;
using NUnit.Framework;

namespace NUnit.Engine.Services
{
    /// <summary>
    /// ExtensionService finds and installs all extensions when it starts, including
    /// those in the directories it was given beforehand. The IExtensionService setup
    /// methods are obsolete: InstallExtensions does nothing, and FindExtensionAssemblies
    /// only works before the service starts.
    /// </summary>
    public class ExtensionServiceTests
    {
        private static readonly string[] RelativeDirectory = { "relative-extensions" };
        private static readonly string[] SomeExtension = { "Some.Extension" };
        private static readonly string[] OtherExtension = { "Other.Extension" };

        private ExtensionService _service = null!;
        private string _tempDir = null!;

        [SetUp]
        public void CreateService()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "nunit-extension-service-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
            _service = new ExtensionService();
            new ServiceContext().Add(_service); // A service must belong to a context to start.
        }

        [TearDown]
        public void StopService()
        {
            if (_service.Status == ServiceStatus.Started)
                _service.StopService();
            _service.Dispose();
            Directory.Delete(_tempDir, true);
        }

        [Test]
        public void EngineDoesNotDeclareAFrameworkDriverPoint()
        {
            // Framework drivers are hosted by agents, which declare their own extension point.
            _service.StartService();

            Assert.That(_service.ExtensionPoints.Select(ep => ep.Path), Does.Not.Contain("/NUnit/Engine/FrameworkDrivers"));
        }

        [Test]
        public void EngineIsTheHostOfItsExtensions()
        {
            Assert.That(_service._extensionManager.HostAssembly, Is.SameAs(typeof(ExtensionService).Assembly));
        }

        [Test]
        public void EngineIsTheHostWhateverFileSystemIsUsed()
        {
            using var service = new ExtensionService(Substitute.For<NUnit.FileSystemAccess.IFileSystem>());

            Assert.That(service._extensionManager.HostAssembly, Is.SameAs(typeof(ExtensionService).Assembly));
        }

        [Test]
        public void DirectoriesSetBeforeStartAreRecorded()
        {
            _service.SetExtensionDirectories(new[] { _tempDir });

            _service.StartService();

            Assert.That(_service.Status, Is.EqualTo(ServiceStatus.Started));
            Assert.That(_service.ExtensionDirectories, Is.EqualTo(new[] { _tempDir }));
        }

        [Test]
        public void RelativeDirectoriesAreRecordedAsAbsolute()
        {
            // Agents don't share the engine's current directory.
            _service.SetExtensionDirectories(RelativeDirectory);

            Assert.That(_service.ExtensionDirectories, Is.EqualTo(new[] { Path.GetFullPath("relative-extensions") }));
        }

        [Test]
        public void RequestsToEnableOrDisableAreRecorded()
        {
            _service.StartService();

            _service.EnableExtension("Some.Extension", true);
            _service.EnableExtension("Other.Extension", false);

            Assert.That(_service.EnabledExtensions, Is.EqualTo(SomeExtension));
            Assert.That(_service.DisabledExtensions, Is.EqualTo(OtherExtension));
        }

        [Test]
        public void TheLastRequestForAnExtensionIsKept()
        {
            _service.StartService();

            _service.EnableExtension("Some.Extension", true);
            _service.EnableExtension("Some.Extension", false);

            Assert.That(_service.EnabledExtensions, Is.Empty);
            Assert.That(_service.DisabledExtensions, Is.EqualTo(SomeExtension));
        }

        [Test]
        public void DirectoriesCannotBeSetAfterStart()
        {
            _service.StartService();

            Assert.That(() => _service.SetExtensionDirectories(new[] { _tempDir }), Throws.InvalidOperationException);
        }

        [Test]
        public void RunnersSeeEveryExtensionPointWithItsExtensions()
        {
            _service.StartService();

            var expected = _service.ExtensionPoints.ToDictionary(
                ep => ep.Path,
                ep => ep.Extensions.Select(n => n.TypeName).ToArray());

            var actual = ((IExtensionService)_service).ExtensionPoints.ToDictionary(
                ep => ep.Path,
                ep => ep.Extensions.Select(n => n.TypeName).ToArray());

            Assert.That(expected, Is.Not.Empty);
            Assert.That(actual, Is.EquivalentTo(expected));
        }

        [Test]
        public void RunnersSeeEveryExtension()
        {
            _service.StartService();

            var expected = _service.Extensions.Select(n => (n.TypeName, n.Path, n.Status.ToString())).ToArray();

            var actual = ((IExtensionService)_service).Extensions.Select(n => (n.TypeName, n.Path, n.Status.ToString())).ToArray();

            Assert.That(expected, Is.Not.Empty, "No extensions were installed at start");
            Assert.That(actual, Is.EquivalentTo(expected));
        }

        [Test]
        public void RunnersSeeExtensionsEnabledAndDisabled()
        {
            _service.StartService();
            string typeName = _service.Extensions.First().TypeName;

            _service.EnableExtension(typeName, false);
            bool disabled = ((IExtensionService)_service).Extensions.Single(n => n.TypeName == typeName).Enabled;
            _service.EnableExtension(typeName, true);
            bool enabled = ((IExtensionService)_service).Extensions.Single(n => n.TypeName == typeName).Enabled;

            Assert.That(disabled, Is.False);
            Assert.That(enabled, Is.True);
        }

#pragma warning disable CS0618 // Exercising the obsolete members is the point of these tests.
        [Test]
        public void ObsoleteFindExtensionAssembliesBeforeStartAddsDirectory()
        {
            ((IExtensionService)_service).FindExtensionAssemblies(_tempDir);

            _service.StartService();

            Assert.That(_service.ExtensionDirectories, Is.EqualTo(new[] { _tempDir }));
        }

        [Test]
        public void ObsoleteFindExtensionAssembliesAfterStartThrows()
        {
            _service.StartService();

            Assert.That(() => ((IExtensionService)_service).FindExtensionAssemblies(_tempDir),
                Throws.InvalidOperationException.With.Message.Contains("ExtensionDirectories"));
        }

        [Test]
        public void ExtensionsAreInstalledAtStartAndObsoleteInstallDoesNothing()
        {
            _service.StartService();
            int installed = _service.GetExtensionNodes("/NUnit/Engine/AgentLaunchers").Count();
            Assert.That(installed, Is.GreaterThan(0), "No agent launchers were installed at start");

            ((IExtensionService)_service).InstallExtensions();

            Assert.That(_service.GetExtensionNodes("/NUnit/Engine/AgentLaunchers").Count(), Is.EqualTo(installed));
        }
#pragma warning restore CS0618
    }
}
