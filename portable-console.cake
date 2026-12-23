using System.IO.Compression;

/// <summary>
/// Creates the framework-dependent archive from the same published payload used
/// by the dotnet tool. The tool package remains the only modern NuGet package.
/// </summary>
public static class PortableConsole
{
    private const string ToolPayload = "tools/net10.0/any/";

    public static string ArchivePath =>
        BuildSettings.PackageDirectory + $"NUnit.ConsoleRunner.NetCore.{BuildSettings.PackageVersion}.zip";

    public static void CreateArchive(string toolPackage)
    {
        using var package = ZipFile.OpenRead(toolPackage);
        using var file = System.IO.File.Create(ArchivePath);
        using var archive = new ZipArchive(file, ZipArchiveMode.Create);

        foreach (var entry in package.Entries.Where(entry => entry.FullName.StartsWith(ToolPayload, StringComparison.Ordinal) && entry.Name.Length != 0))
        {
            var name = entry.FullName.Substring(ToolPayload.Length);
            if (name == "DotnetToolSettings.xml")
                continue;

            var destination = archive.CreateEntry(name, CompressionLevel.Optimal);
            // Preserve the POSIX launcher's executable permission in a ZIP built on Windows.
            if (name == "launchers/nunit-netcore-console")
                destination.ExternalAttributes = 0x81ED << 16;

            using var input = entry.Open();
            using var output = destination.Open();
            input.CopyTo(output);
        }

        foreach (var name in new[] { "README.md", "LICENSE.txt", "NOTICES.txt" })
            if (!package.Entries.Any(entry => entry.FullName == ToolPayload + name))
                archive.CreateEntryFromFile(BuildSettings.ProjectDirectory + name, name);
    }
}

/// <summary>
/// Exercises the archive from a clean directory outside the installed NuGet agents.
/// </summary>
public class PortableConsoleTester : TestRunner, IPackageTestRunner
{
    public int RunPackageTest(string arguments, bool redirectOutput)
    {
        var directory = System.IO.Directory.CreateTempSubdirectory("nunit-portable-").FullName;
        try
        {
            ZipFile.ExtractToDirectory(PortableConsole.ArchivePath, directory);
            var executable = System.IO.Path.Combine(directory, "nunit-netcore-console.exe");
            if (base.RunPackageTest(executable, "--version", true) != 0)
                throw new InvalidOperationException("The portable console could not start.");

            return base.RunPackageTest(executable, arguments, redirectOutput);
        }
        finally
        {
            if (System.IO.Directory.Exists(directory))
                System.IO.Directory.Delete(directory, recursive: true);
        }
    }
}

/// <summary>
/// Packages the modern Windows apphost and its dependencies for Chocolatey.
/// Agents are installed using Chocolatey dependencies, as for the Framework runner.
/// </summary>
public class NetCoreChocolateyPackage : ChocolateyPackage
{
    private readonly IsolatedDotNetToolPackage _toolPackage;

    public NetCoreChocolateyPackage(IsolatedDotNetToolPackage toolPackage, string description,
        IPackageTestRunner testRunner, IEnumerable<PackageTest> tests)
        : base("nunit-console-runner-netcore",
            title: "NUnit Console Runner V4 (.NET 10)",
            summary: "Console runner for the NUnit unit-testing framework.",
            description: description + "\r\n\nThe .NET 10 runtime is required to run this console.",
            releaseNotes: new[] { "https://docs.nunit.org/articles/nunit-engine/release-notes.html" },
            tags: new[] { "nunit", "console", "runner", "test", "testing", "tdd" },
            packageContent: new PackageContent().WithDependencies(KnownExtensions.BundledChocolateyAgents),
            checks: new PackageCheck[]
            {
                HasDirectory("tools").WithFiles("nunit-netcore-console.exe", "nunit-netcore-console.dll",
                    "nunit-netcore-console.runtimeconfig.json", "nunit-netcore-console.deps.json",
                    "nunit.engine.dll", "LICENSE.txt", "NOTICES.txt", "VERIFICATION.txt"),
                HasDependencies(KnownExtensions.BundledChocolateyAgents)
            },
            testRunner: testRunner, tests: tests)
    {
        _toolPackage = toolPackage;
    }

    public override void BuildPackage()
    {
        _toolPackage.BuildPackage();
        var directory = System.IO.Directory.CreateTempSubdirectory("nunit-choco-").FullName;
        try
        {
            ZipFile.ExtractToDirectory(PortableConsole.ArchivePath, directory);
            var settings = ChocolateyPackSettings;
            settings.IconUrl = new Uri("https://cdn.rawgit.com/nunit/resources/master/images/icon/nunit_256.png");
            settings.DocsUrl = new Uri("https://github.com/nunit/docs/wiki/Console-Command-Line");
            foreach (var file in System.IO.Directory.EnumerateFiles(directory, "*", System.IO.SearchOption.AllDirectories))
            {
                var relative = System.IO.Path.GetRelativePath(directory, file).Replace('\\', '/');
                if (relative.StartsWith("NUnit.Extension.", StringComparison.OrdinalIgnoreCase) ||
                    relative.StartsWith("launchers/", StringComparison.Ordinal))
                    continue;

                var target = System.IO.Path.GetDirectoryName("tools/" + relative);
                settings.Files.Add(new ChocolateyNuSpecContent { Source = file, Target = target });
            }

            settings.Files.Add(new ChocolateyNuSpecContent
            {
                Source = BuildSettings.ProjectDirectory + "choco/VERIFICATION.txt",
                Target = "tools"
            });
            _context.ChocolateyPack(settings);
        }
        finally
        {
            if (System.IO.Directory.Exists(directory))
                System.IO.Directory.Delete(directory, recursive: true);
        }
    }
}
