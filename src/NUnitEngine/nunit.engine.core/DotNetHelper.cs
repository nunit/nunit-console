// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Reflection;
using System.Xml.Linq;

namespace NUnit.Engine
{
    public static class DotNet
    {
        private const string X64_SUBKEY1 = @"SOFTWARE\dotnet\SetUp\InstalledVersions\x64\sharedHost\";
        private const string X64_SUBKEY2 = @"SOFTWARE\WOW6432Node\dotnet\SetUp\InstalledVersions\x64\";
        private const string X86_SUBKEY1 = @"SOFTWARE\dotnet\SetUp\InstalledVersions\x86\InstallLocation\";
        private const string X86_SUBKEY2 = @"SOFTWARE\WOW6432Node\dotnet\SetUp\InstalledVersions\x86\";

        private static readonly Lazy<string> _x64InstallDirectory = new Lazy<string>(() => DiscoverInstallDirectory(false));
        private static readonly Lazy<string> _x86InstallDirectory = new Lazy<string>(() => DiscoverInstallDirectory(true));

        private static string DiscoverInstallDirectory(bool x86) => ResolveInstallDirectory(
            Environment.GetEnvironmentVariable(x86 ? "DOTNET_ROOT_X86" : "DOTNET_ROOT"),
            () => GetDefaultInstallDirectory(x86), Environment.GetEnvironmentVariable("PATH"), x86);

        private static string GetDefaultInstallDirectory(bool x86)
        {
#pragma warning disable CA1416
            if (OS.IsWindows)
                return x86
                    ? (string)Registry.LocalMachine.OpenSubKey(X86_SUBKEY1)?.GetValue("InstallLocation") ??
                      (string)Registry.LocalMachine.OpenSubKey(X86_SUBKEY2)?.GetValue("InstallLocation") ?? @"C:\Program Files (x86)\dotnet"
                    : (string)Registry.LocalMachine.OpenSubKey(X64_SUBKEY1)?.GetValue("Path") ??
                      (string)Registry.LocalMachine.OpenSubKey(X64_SUBKEY2)?.GetValue("Path") ?? @"C:\Program Files\dotnet";
#pragma warning restore CA1416

            string[] locations = ["/usr/share/dotnet", "/usr/lib/dotnet", "/usr/local/share/dotnet"];
            return locations.FirstOrDefault(IsInstallDirectory) ?? locations[0];
        }

        /// <summary>
        /// Resolves a .NET installation without starting the host. An empty override
        /// is equivalent to an unset override. Preserve the normal installation
        /// preference and search PATH if that installation is unavailable.
        /// </summary>
        internal static string ResolveInstallDirectory(string configuredRoot, Func<string> getDefaultDirectory,
            string searchPath, bool x86)
        {
            if (!string.IsNullOrEmpty(configuredRoot))
                return configuredRoot;

            string defaultDirectory = getDefaultDirectory();
            if (IsInstallDirectory(defaultDirectory))
                return defaultDirectory;

            string executableName = OS.IsWindows ? "dotnet.exe" : "dotnet";
            foreach (string entry in (searchPath ?? string.Empty).Split(Path.PathSeparator))
            {
                string directory = entry.Trim('"');
                if (string.IsNullOrEmpty(directory))
                    continue;

                try
                {
                    string executable = Path.Combine(directory, executableName);
                    if (!File.Exists(executable))
                        continue;

                    if (OS.IsWindows)
                    {
                        if (!IsExpectedWindowsHostArchitecture(executable, x86))
                            continue;
                    }
                    else if (!IsInstallDirectory(directory))
                    {
                        // Unix installations commonly expose dotnet through a symlink in PATH.
                        directory = Path.GetDirectoryName(ResolveUnixExecutable(executable)) ?? directory;
                    }

                    if (IsInstallDirectory(directory))
                        return Path.GetFullPath(directory);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                {
                    // An unusable PATH entry cannot prevent looking at later entries.
                }
            }

            return defaultDirectory;
        }

        private static bool IsInstallDirectory(string directory) =>
            File.Exists(Path.Combine(directory, OS.IsWindows ? "dotnet.exe" : "dotnet")) &&
            Directory.Exists(Path.Combine(directory, "shared"));

        // PATH can contain the other architecture on Windows. Do not report its
        // runtimes as available to the requested architecture.
        private static bool IsExpectedWindowsHostArchitecture(string executable, bool x86)
        {
            using var stream = File.OpenRead(executable);
            using var reader = new BinaryReader(stream);
            if (stream.Length < 64 || reader.ReadUInt16() != 0x5a4d)
                return false;

            stream.Position = 0x3c;
            int offset = reader.ReadInt32();
            if (offset < 0 || offset > stream.Length - 6)
                return false;

            stream.Position = offset;
            if (reader.ReadUInt32() != 0x00004550)
                return false;

            ushort machine = reader.ReadUInt16();
            return x86 ? machine == 0x014c : machine == 0x8664 || machine == 0xaa64;
        }

        // realpath is available to both the netstandard and Framework/Mono builds,
        // unlike the managed ResolveLinkTarget API. It does not launch a process.
        private static string ResolveUnixExecutable(string executable)
        {
            IntPtr resolved = RealPath(executable, IntPtr.Zero);
            if (resolved == IntPtr.Zero)
                return executable;

            try
            {
                return Marshal.PtrToStringAnsi(resolved) ?? executable;
            }
            finally
            {
                Free(resolved);
            }
        }

        [DllImport("libc", EntryPoint = "realpath")]
        private static extern IntPtr RealPath(string path, IntPtr buffer);

        [DllImport("libc", EntryPoint = "free")]
        private static extern void Free(IntPtr buffer);

        private static Lazy<List<RuntimeInfo>> _x64Runtimes = new Lazy<List<RuntimeInfo>>(() => [.. GetAllRuntimes(x86: false)]);
        private static Lazy<List<RuntimeInfo>> _x86Runtimes = new Lazy<List<RuntimeInfo>>(() => [.. GetAllRuntimes(x86: true)]);

        /// <summary>
        /// DotNet.RuntimeInfo holds information about a single installed runtime.
        /// </summary>
        public class RuntimeInfo
        {
            /// <summary>
            /// Gets the runtime name, e.g. Microsoft.NetCore.App, Microsoft.AspNetCore.App or Microsoft.WindowsDesktop.App.
            /// </summary>
            public string Name { get; }

            /// <summary>
            /// Gets the package version as a string, possibly including a pre-release suffix.
            /// </summary>
            public string PackageVersion { get; }

            /// <summary>
            /// Gets the path to the directory containing assemblies for this runtime
            /// </summary>
            public string Path { get; }

            /// <summary>
            /// Gets a flag, which is true if this runtime is a pre-release, otherwise fales.
            /// </summary>
            public bool IsPreRelease { get; }

            /// <summary>
            /// Gets the three-part version of this  runtime.
            /// </summary>
            public Version Version { get; }

            /// <summary>
            /// Gets the pre-release suffix if IsPreRelease is true, otherwise null
            /// </summary>
            public string PreReleaseSuffix { get; }


            /// <summary>
            /// Constructs a Runtime instance.
            /// </summary>
            public RuntimeInfo(string name, string packageVersion, string path)
            {
                Name = name;
                PackageVersion = packageVersion;
                Path = path;

                int metadata = PackageVersion.IndexOf('+');
                string version = metadata < 0 ? PackageVersion : PackageVersion.Substring(0, metadata);
                int dash = version.IndexOf('-');
                IsPreRelease = dash > 0;

                if (IsPreRelease)
                {
                    Version = new Version(version.Substring(0, dash));
                    PreReleaseSuffix = packageVersion.Substring(dash + 1);
                }
                else
                    Version = new Version(version);
            }

            /// <summary>
            /// Parses a single line from the --list-runtimes display to create 
            /// an instance of DotNet.RuntimeInfo.
            /// </summary>
            /// <param name="line">Line from execution of dotnet --list-runtimes</param>
            /// <returns>A DotNet.RuntimeInfo</returns>
            public static RuntimeInfo Parse(string line)
            {
                string[] parts = line.Trim().Split([' '], 3);
                return new RuntimeInfo(parts[0], parts[1], parts[2].Trim(['[', ']']));
            }
        }

        /// <summary>
        /// Get the correct install directory, depending on whether we need X86 or X64 architecture.
        /// </summary>
        /// <param name="x86">Flag indicating whether the X86 architecture is needed</param>
        public static string GetInstallDirectory(bool x86) => x86
            ? _x86InstallDirectory.Value : _x64InstallDirectory.Value;

        /// <summary>
        /// Get the correct dotnet.exe, depending on whether we need X86 or X64 architecture.
        /// </summary>
        /// <param name="x86">Flag indicating whether the X86 architecture is needed</param>
        public static string GetDotnetExecutable(bool x86) => 
            Path.Combine(GetInstallDirectory(x86), OS.IsWindows ? "dotnet.exe" : "dotnet");

        /// <summary>
        /// Gets an enumeration of all installed runtimes matching the specified name and x86 flag.
        /// </summary>
        /// <param name="name">Name of the requested runtime</param>
        /// <param name="x86">Flag indicating whether the X86 architecture is needed</param>
        public static IEnumerable<RuntimeInfo> GetRuntimes(string name, bool x86)
        {
            var runtimes = x86 ? _x86Runtimes.Value : _x64Runtimes.Value;
            return runtimes.Where(r => r.Name == name);
        }

        /// <summary>
        /// Finds the "best" runtime for a particular asssembly version among those installed.
        /// May return null, if no suitable runtime is available.
        /// </summary>
        /// <param name="targetVersion">The version of assembly sought.</param>
        /// <param name="name">Name of the requested runtime</param>
        /// <param name="x86">Flag indicating whether the X86 architecture is needed</param>
        /// <param name="bestRuntime">Output variable set to the runtime that was found or null</param>
        /// <returns>True if a runtime was found, otherwise false</returns>
        public static bool FindBestRuntime(Version targetVersion, string name, bool x86, out RuntimeInfo bestRuntime) =>
            FindBestRuntime(targetVersion, GetRuntimes(name, x86), out bestRuntime);

        // Internal method used to facilitate testing
        internal static bool FindBestRuntime(Version targetVersion, IEnumerable<RuntimeInfo> availableRuntimes, out RuntimeInfo bestRuntime)
        {
            bestRuntime = null;

            if (targetVersion is null)
                return false;

            foreach (var candidate in availableRuntimes)
            {
                if (candidate.Version.Major > targetVersion.Major ||
                    candidate.Version.Major == targetVersion.Major && candidate.Version.Minor >= candidate.Version.Minor)
                    if (bestRuntime is null || candidate.Version.Major == bestRuntime.Version.Major)
                        bestRuntime = candidate;
            }

            return bestRuntime is not null;
        }

        private static IEnumerable<RuntimeInfo> GetAllRuntimes(bool x86) =>
            GetAllRuntimes(GetInstallDirectory(x86));

        /// <summary>
        /// Discovers installed shared frameworks without invoking the .NET host.
        /// Assembly resolution may call this method while holding runtime locks.
        /// </summary>
        internal static IEnumerable<RuntimeInfo> GetAllRuntimes(string installDirectory)
        {
            var runtimes = new List<RuntimeInfo>();
            if (string.IsNullOrEmpty(installDirectory))
                return runtimes;

            string sharedDirectory = Path.Combine(Path.GetFullPath(installDirectory), "shared");
            foreach (string runtimeDirectory in GetSubdirectories(sharedDirectory))
            {
                string name = Path.GetFileName(runtimeDirectory);
                foreach (string versionDirectory in GetSubdirectories(runtimeDirectory))
                {
                    string packageVersion = Path.GetFileName(versionDirectory);
                    // The .NET host also requires the framework's dependency manifest.
                    // Ignore incomplete installs and directories that aren't runtime versions.
                    if (IsRuntimeVersion(packageVersion) &&
                        File.Exists(Path.Combine(versionDirectory, name + ".deps.json")))
                        runtimes.Add(new RuntimeInfo(name, packageVersion, runtimeDirectory));
                }
            }

            runtimes.Sort(CompareRuntimes);
            return runtimes;
        }

        private static string[] GetSubdirectories(string directory)
        {
            if (!Directory.Exists(directory))
                return Array.Empty<string>();

            try
            {
                return Directory.GetDirectories(directory);
            }
            catch (IOException)
            {
                return Array.Empty<string>();
            }
            catch (UnauthorizedAccessException)
            {
                return Array.Empty<string>();
            }
        }

        // Shared framework directories use three-part semantic versions. The
        // existing RuntimeInfo constructor also accepts ordinary System.Version values,
        // so apply the stricter validation only to discovered directory names.
        private static bool IsRuntimeVersion(string packageVersion)
        {
            int metadata = packageVersion.IndexOf('+');
            if (metadata >= 0 && !ValidIdentifiers(packageVersion.Substring(metadata + 1), false))
                return false;

            string version = metadata < 0 ? packageVersion : packageVersion.Substring(0, metadata);
            int dash = version.IndexOf('-');
            if (dash >= 0 && !ValidIdentifiers(version.Substring(dash + 1), true))
                return false;

            string core = dash < 0 ? version : version.Substring(0, dash);
            return Version.TryParse(core, out var parsed) && parsed.Build >= 0 &&
                parsed.Revision < 0 && parsed.ToString(3) == core;
        }

        private static bool ValidIdentifiers(string value, bool prerelease)
        {
            foreach (string identifier in value.Split('.'))
            {
                if (identifier.Length == 0 ||
                    !identifier.All(c => c >= '0' && c <= '9' ||
                        c >= 'A' && c <= 'Z' || c >= 'a' && c <= 'z' || c == '-'))
                    return false;

                if (prerelease && identifier.Length > 1 && identifier[0] == '0' && IsNumeric(identifier))
                    return false;
            }

            return true;
        }

        private static bool IsNumeric(string identifier) => identifier.All(c => c >= '0' && c <= '9');

        // Match the host's ascending semantic version order, which FindBestRuntime
        // relies on when picking the highest applicable patch.
        private static int CompareRuntimes(RuntimeInfo left, RuntimeInfo right)
        {
            int result = StringComparer.Ordinal.Compare(left.Name, right.Name);
            if (result != 0)
                return result;

            result = left.Version.CompareTo(right.Version);
            if (result != 0)
                return result;

            if (left.IsPreRelease != right.IsPreRelease)
                return left.IsPreRelease ? -1 : 1;

            if (left.IsPreRelease)
            {
                result = ComparePreRelease(left.PreReleaseSuffix, right.PreReleaseSuffix);
                if (result != 0)
                    return result;
            }

            return StringComparer.Ordinal.Compare(left.PackageVersion, right.PackageVersion);
        }

        // Numeric prerelease identifiers sort numerically and before non-numeric
        // identifiers. A shorter sequence sorts first if the existing identifiers match.
        private static int ComparePreRelease(string left, string right)
        {
            // Build metadata does not contribute to semantic version precedence.
            int leftMetadata = left.IndexOf('+');
            if (leftMetadata >= 0)
                left = left.Substring(0, leftMetadata);
            int rightMetadata = right.IndexOf('+');
            if (rightMetadata >= 0)
                right = right.Substring(0, rightMetadata);

            string[] leftParts = left.Split('.');
            string[] rightParts = right.Split('.');
            for (int i = 0; i < Math.Min(leftParts.Length, rightParts.Length); i++)
            {
                bool leftNumeric = IsNumeric(leftParts[i]);
                bool rightNumeric = IsNumeric(rightParts[i]);
                if (leftNumeric != rightNumeric)
                    return leftNumeric ? -1 : 1;

                if (leftNumeric)
                {
                    int length = leftParts[i].Length.CompareTo(rightParts[i].Length);
                    if (length != 0)
                        return length;
                }

                int result = StringComparer.Ordinal.Compare(leftParts[i], rightParts[i]);
                if (result != 0)
                    return result;
            }

            return leftParts.Length.CompareTo(rightParts.Length);
        }
    }
}
