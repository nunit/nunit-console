// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System;
using System.IO;
using System.Linq;
using NUnit.Engine.Services;
using NUnit.Framework;

namespace NUnit.Engine.Runners
{
    /// <summary>
    /// Agents find the extensions they host, such as framework drivers, themselves.
    /// The engine passes them the extension directories and the requests to enable
    /// or disable extensions as settings on every package.
    /// </summary>
    public class MasterTestRunnerExtensionSettingsTests
    {
        private const string DIRECTORIES = ExtensionService.EXTENSION_DIRECTORIES_SETTING;
        private const string ENABLED = ExtensionService.ENABLED_EXTENSIONS_SETTING;
        private const string DISABLED = ExtensionService.DISABLED_EXTENSIONS_SETTING;

        private string _dir1 = null!;
        private string _dir2 = null!;
        private ExtensionService _extensionService = null!;
        private FakeServiceContext _services = null!;

        [SetUp]
        public void CreateServices()
        {
            _dir1 = CreateTempDirectory();
            _dir2 = CreateTempDirectory();
            _extensionService = new ExtensionService();
            _services = new FakeServiceContext { ExtensionService = _extensionService };
        }

        [TearDown]
        public void RemoveDirectories()
        {
            _services.ServiceManager.StopServices();
            _extensionService.Dispose();
            Directory.Delete(_dir1, true);
            Directory.Delete(_dir2, true);
        }

        [Test]
        public void WithNothingRequestedNoSettingsAreAdded()
        {
            _services.Initialize();

            var package = CreateRunnerPackage();

            foreach (var p in AllPackages(package))
            {
                Assert.That(p.Settings.HasSetting(DIRECTORIES), Is.False);
                Assert.That(p.Settings.HasSetting(ENABLED), Is.False);
                Assert.That(p.Settings.HasSetting(DISABLED), Is.False);
            }
        }

        [Test]
        public void EveryPackageGetsTheExtensionDirectories()
        {
            _extensionService.SetExtensionDirectories(new[] { _dir1, _dir2 });
            _services.Initialize();

            var package = CreateRunnerPackage();

            foreach (var p in AllPackages(package))
                Assert.That(p.Settings.GetSetting(DIRECTORIES), Is.EqualTo(_dir1 + Path.PathSeparator + _dir2), p.Name);
        }

        [Test]
        public void EveryPackageGetsTheRequestsToEnableAndDisable()
        {
            _services.Initialize();
            _extensionService.EnableExtension("Some.Extension", true);
            _extensionService.EnableExtension("Other.Extension", false);
            _extensionService.EnableExtension("Third.Extension", false);

            var package = CreateRunnerPackage();

            foreach (var p in AllPackages(package))
            {
                Assert.That(p.Settings.GetSetting(ENABLED), Is.EqualTo("Some.Extension"), p.Name);
                Assert.That(p.Settings.GetSetting(DISABLED), Is.EqualTo("Other.Extension;Third.Extension"), p.Name);
            }
        }

        private TestPackage CreateRunnerPackage()
        {
            var package = new TestPackage("test1.dll", "test2.dll");
            using (new MasterTestRunner(_services, package))
                return package;
        }

        private static TestPackage[] AllPackages(TestPackage package) =>
            new[] { package }.Concat(package.SubPackages.SelectMany(AllPackages)).ToArray();

        private static string CreateTempDirectory()
        {
            var dir = Path.Combine(Path.GetTempPath(), "nunit-extension-settings-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }
    }
}
