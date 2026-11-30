// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System;
using System.IO;
using System.Linq;
using NUnit.Engine.Services;
using NUnit.Framework;

namespace NUnit.Engine
{
    /// <summary>
    /// Hosts give extension directories to the engine before it is initialized.
    /// Initialization then finds and installs every extension in one step, so
    /// no host needs a separate InstallExtensions() call.
    /// </summary>
    [NonParallelizable] // Some tests set NUNIT_EXTENSION_DIRECTORIES for the process.
    public class TestEngineInitializationTests
    {
        private const string ENV_VAR = "NUNIT_EXTENSION_DIRECTORIES";

        private TestEngine _engine = null!;
        private string? _savedEnvironment;
        private string _tempDir = null!;

        [SetUp]
        public void CreateEngine()
        {
            _savedEnvironment = Environment.GetEnvironmentVariable(ENV_VAR);
            Environment.SetEnvironmentVariable(ENV_VAR, null);

            _tempDir = Path.Combine(Path.GetTempPath(), "nunit-engine-init-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);

            _engine = new TestEngine { InternalTraceLevel = InternalTraceLevel.Off };
        }

        [TearDown]
        public void DisposeEngine()
        {
            _engine.Dispose();
            Environment.SetEnvironmentVariable(ENV_VAR, _savedEnvironment);
            Directory.Delete(_tempDir, true);
        }

        [Test]
        public void ExtensionDirectoriesCanBeAddedBeforeInitialize()
        {
            Assert.That(_engine.ExtensionDirectories, Is.Empty);

            _engine.ExtensionDirectories.Add(_tempDir);

            Assert.That(_engine.ExtensionDirectories, Is.EqualTo(new[] { _tempDir }));
        }

        [Test]
        public void ExtensionDirectoriesAreReadOnlyAfterInitialize()
        {
            _engine.Initialize();

            Assert.That(() => _engine.ExtensionDirectories.Add(_tempDir),
                Throws.InvalidOperationException.With.Message.Contains("before the engine is initialized"));
        }

        [Test]
        public void ExtensionDirectoriesAreReadOnlyAfterServicesAreUsed()
        {
            _ = ((ITestEngine)_engine).Services;

            Assert.That(() => _engine.ExtensionDirectories.Add(_tempDir), Throws.InvalidOperationException);
        }

        [Test]
        public void InitializeInstallsExtensionsWithoutAnotherCall()
        {
            // The agents staged beside this assembly are found by the automatic search.
            _engine.Initialize();

            var launchers = _engine.Services.GetService<ExtensionService>().GetExtensionNodes("/NUnit/Engine/AgentLaunchers");

            Assert.That(launchers, Is.Not.Empty, "No agent launchers were installed");
        }

        [Test]
        public void InitializePassesDirectoriesToExtensionService()
        {
            _engine.ExtensionDirectories.Add(_tempDir);

            _engine.Initialize();

            var service = _engine.Services.GetService<ExtensionService>();
            Assert.That(service.ExtensionDirectories, Is.EqualTo(new[] { _tempDir }));
        }

        [Test]
        public void EnvironmentVariableDirectoriesComeFirst()
        {
            string fromEnvironment1 = Directory.CreateDirectory(Path.Combine(_tempDir, "env1")).FullName;
            string fromEnvironment2 = Directory.CreateDirectory(Path.Combine(_tempDir, "env2")).FullName;
            string fromHost = Directory.CreateDirectory(Path.Combine(_tempDir, "host")).FullName;
            Environment.SetEnvironmentVariable(ENV_VAR, fromEnvironment1 + Path.PathSeparator + fromEnvironment2 + Path.PathSeparator);
            _engine.ExtensionDirectories.Add(fromHost);

            _engine.Initialize();

            var expected = new[] { fromEnvironment1, fromEnvironment2, fromHost };
            Assert.That(_engine.ExtensionDirectories, Is.EqualTo(expected));
            Assert.That(_engine.Services.GetService<ExtensionService>().ExtensionDirectories, Is.EqualTo(expected));
        }

        [Test]
        public void InitializeTwiceDoesNothingTheSecondTime()
        {
            _engine.ExtensionDirectories.Add(_tempDir);
            _engine.Initialize();

            Assert.That(() => _engine.Initialize(), Throws.Nothing);

            Assert.That(_engine.ExtensionDirectories, Is.EqualTo(new[] { _tempDir }), "Directories were added twice");
        }

        [Test]
        public void DirectoriesForServicesAlreadyStartedByTheHostAreRejected()
        {
            // A host that adds and starts its own services can't then hand over directories.
            _engine.Services.Add(new ExtensionService());
            _engine.Services.ServiceManager.StartServices();
            _engine.ExtensionDirectories.Add(_tempDir);

            Assert.That(() => _engine.Initialize(), Throws.InvalidOperationException);
        }
    }
}
