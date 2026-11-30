// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System;
using System.IO;
using System.Linq;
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
        public void DirectoriesSetBeforeStartAreRecorded()
        {
            _service.SetExtensionDirectories(new[] { _tempDir });

            _service.StartService();

            Assert.That(_service.Status, Is.EqualTo(ServiceStatus.Started));
            Assert.That(_service.ExtensionDirectories, Is.EqualTo(new[] { _tempDir }));
        }

        [Test]
        public void DirectoriesCannotBeSetAfterStart()
        {
            _service.StartService();

            Assert.That(() => _service.SetExtensionDirectories(new[] { _tempDir }), Throws.InvalidOperationException);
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
