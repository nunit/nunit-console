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

        [TestCase(null)]
        [TestCase("")]
        public void UnsetOrEmptyOverrideUsesNormalInstallation(string configuredRoot)
        {
            string normal = CreateHost("normal", false);
            string alternate = CreateHost("alternate", false);
            Assert.That(DotNet.ResolveInstallDirectory(configuredRoot, () => normal, alternate, false), Is.EqualTo(normal));
        }

        [Test]
        public void NonemptyOverrideTakesPrecedenceEvenWhenMissing()
        {
            string configured = Path.Combine(_root, "explicit root");
            string alternate = CreateHost("alternate", false);
            Assert.That(DotNet.ResolveInstallDirectory(configured, () => throw new InvalidOperationException(), alternate, false),
                Is.EqualTo(configured));
        }

        [TestCase(null)]
        [TestCase("")]
        public void UnsetOrEmptyOverrideFindsCustomPathInstallation(string configuredRoot)
        {
            string alternate = CreateHost("custom root", false);
            string unusable = Path.Combine(_root, "empty");
            Directory.CreateDirectory(unusable);
            string path = string.Join(Path.PathSeparator.ToString(), new[] { unusable, "\"" + alternate + "\"" });
            Assert.That(DotNet.ResolveInstallDirectory(configuredRoot, () => unusable, path, false), Is.EqualTo(alternate));
        }

        [Test]
        public void MissingInstallationReturnsNormalFallback()
        {
            string missing = Path.Combine(_root, "missing");
            Assert.That(DotNet.ResolveInstallDirectory(string.Empty, () => missing, missing, false), Is.EqualTo(missing));
        }

        [Test]
        [Platform("Win")]
        public void PathFallbackDoesNotConfuse32And64BitHosts()
        {
            string x64 = CreateHost("x64", false);
            string x86 = CreateHost("x86", true);
            string missing = Path.Combine(_root, "missing");
            Assert.That(DotNet.ResolveInstallDirectory(string.Empty, () => missing, x64, true), Is.EqualTo(missing));
            Assert.That(DotNet.ResolveInstallDirectory(string.Empty, () => missing, x86, false), Is.EqualTo(missing));
            string path = string.Join(Path.PathSeparator.ToString(), new[] { x64, x86 });
            Assert.That(DotNet.ResolveInstallDirectory(string.Empty, () => missing, path, true), Is.EqualTo(x86));
            Assert.That(DotNet.ResolveInstallDirectory(string.Empty, () => missing, path, false), Is.EqualTo(x64));
        }

#if NET6_0_OR_GREATER
        [Test]
        [Platform(Exclude = "Win")]
        public void PathFallbackFollowsUnixHostSymlink()
        {
            string installation = CreateHost("installation", false);
            string links = Path.Combine(_root, "links");
            Directory.CreateDirectory(links);
            File.CreateSymbolicLink(Path.Combine(links, "dotnet"), Path.Combine(installation, "dotnet"));
            string runtime = Path.Combine(installation, "shared", RuntimeName, "8.0.22");
            Directory.CreateDirectory(runtime);
            File.WriteAllText(Path.Combine(runtime, RuntimeName + ".deps.json"), string.Empty);
            string discovered = DotNet.ResolveInstallDirectory(string.Empty, () => Path.Combine(_root, "missing"), links, false);
            Assert.That(discovered, Is.Not.EqualTo(links));
            Assert.That(DotNet.GetAllRuntimes(discovered).Single().PackageVersion, Is.EqualTo("8.0.22"));
        }
#endif

        private string CreateHost(string name, bool x86)
        {
            string directory = Path.Combine(_root, name);
            Directory.CreateDirectory(Path.Combine(directory, "shared"));
            string host = Path.Combine(directory, OS.IsWindows ? "dotnet.exe" : "dotnet");
            using var stream = File.Create(host);
            if (OS.IsWindows)
            {
                // Only the PE identification fields matter; never execute the fixture.
                using var writer = new BinaryWriter(stream);
                writer.Write((ushort)0x5a4d);
                stream.Position = 0x3c;
                writer.Write(64);
                writer.Write(0x00004550u);
                writer.Write((ushort)(x86 ? 0x014c : 0x8664));
            }
            return directory;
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
