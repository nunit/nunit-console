// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System;
using System.IO;
using System.Linq;
using NUnit.Framework;

namespace NUnit.Engine
{
    /// <summary>
    /// Exercises runtime discovery using a synthetic .NET installation without
    /// an executable, so no child process can be needed to enumerate it.
    /// </summary>
    public class DotNetRuntimeDiscoveryTests
    {
        private const string RuntimeName = "Microsoft.NETCore.App";
        private static readonly string[] FrameworkNames =
        {
            "Microsoft.AspNetCore.App", RuntimeName, "Microsoft.WindowsDesktop.App"
        };
        private static readonly string[] OrderedVersions =
        {
            "8.0.2", "8.0.22", "9.0.0-2", "9.0.0-10",
            "9.0.0-preview", "9.0.0-preview.2", "9.0.0-preview.2+build.1",
            "9.0.0-preview.10", "9.0.0-rc.1", "9.0.0", "10.0.0"
        };
        private string _root;

        [SetUp]
        public void CreateInstallation()
        {
            _root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
        }

        [TearDown]
        public void RemoveInstallation()
        {
            Directory.Delete(_root, true);
        }

        [Test]
        public void MissingSharedDirectoryReturnsNoRuntimes()
        {
            Assert.That(DotNet.GetAllRuntimes(_root), Is.Empty);
        }

        [Test]
        public void IgnoresNonVersionFoldersAndIncompleteInstalls()
        {
            AddRuntime(RuntimeName, "8.0.22");
            AddRuntime(RuntimeName, "8.0.23", false);
            AddRuntime(RuntimeName, "not-a-version");
            AddRuntime(RuntimeName, "8.0");
            AddRuntime(RuntimeName, "8.0.2.4");
            AddRuntime(RuntimeName, "08.0.22");
            AddRuntime(RuntimeName, "9.0.0-");
            AddRuntime(RuntimeName, "9.0.0-preview.01");
            AddRuntime(RuntimeName, "9.0.0-preview..1");
            AddRuntime(RuntimeName, "9.0.0+$");

            var runtimes = DotNet.GetAllRuntimes(_root).ToArray();

            Assert.That(runtimes.Select(r => r.PackageVersion), Is.EqualTo(new[] { "8.0.22" }));
        }

        [Test]
        public void ReadsEveryFrameworkWithTheOriginalRuntimeInfoPath()
        {
            AddRuntime(RuntimeName, "8.0.22");
            AddRuntime("Microsoft.AspNetCore.App", "9.0.0-rc.1");
            AddRuntime("Microsoft.WindowsDesktop.App", "10.0.0+build.1");

            var runtimes = DotNet.GetAllRuntimes(_root).ToArray();

            Assert.That(runtimes.Select(r => r.Name), Is.EqualTo(FrameworkNames));
            Assert.That(runtimes.Select(r => r.Path), Is.EqualTo(runtimes.Select(r =>
                Path.Combine(_root, "shared", r.Name))));
            Assert.That(runtimes[0].Version, Is.EqualTo(new Version(9, 0, 0)));
            Assert.That(runtimes[0].PreReleaseSuffix, Is.EqualTo("rc.1"));
            Assert.That(runtimes[2].Version, Is.EqualTo(new Version(10, 0, 0)));
            Assert.That(runtimes[2].IsPreRelease, Is.False);
        }

        [Test]
        public void SortsVersionsNumericallyWithPrereleasesBeforeStableVersions()
        {
            foreach (string version in new[]
            {
                "10.0.0", "9.0.0-rc.1", "8.0.22", "9.0.0-preview.10",
                "9.0.0", "8.0.2", "9.0.0-preview.2", "9.0.0-preview",
                "9.0.0-2", "9.0.0-10", "9.0.0-preview.2+build.1"
            })
                AddRuntime(RuntimeName, version);

            var runtimes = DotNet.GetAllRuntimes(_root).ToArray();

            Assert.That(runtimes.Select(r => r.PackageVersion), Is.EqualTo(OrderedVersions));
            Assert.That(runtimes.Single(r => r.PackageVersion == "9.0.0-preview.2+build.1").PreReleaseSuffix,
                Is.EqualTo("preview.2+build.1"));
            Assert.That(DotNet.FindBestRuntime(new Version(8, 0, 0), runtimes, out var best), Is.True);
            Assert.That(best.PackageVersion, Is.EqualTo("8.0.22"));
            Assert.That(DotNet.FindBestRuntime(new Version(9, 0, 0), runtimes, out best), Is.True);
            Assert.That(best.PackageVersion, Is.EqualTo("9.0.0"));
        }

        private void AddRuntime(string name, string packageVersion, bool hasManifest = true)
        {
            string path = Path.Combine(_root, "shared", name, packageVersion);
            Directory.CreateDirectory(path);
            if (hasManifest)
                File.WriteAllText(Path.Combine(path, name + ".deps.json"), "{}");
        }
    }
}
