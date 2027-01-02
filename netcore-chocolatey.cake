using System.IO.Compression;

/// <summary>
/// Packages the modern Windows apphost and its dependencies directly from the dotnet tool package.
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
                    "nunit.engine.dll", "nunit.agent.core.dll", "LICENSE.txt", "NOTICES.txt", "VERIFICATION.txt"),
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
            ZipFile.ExtractToDirectory(_toolPackage.PackageFilePath.ToString(), directory);
            var payload = System.IO.Path.Combine(directory, "tools", "net10.0", "any");
            var settings = ChocolateyPackSettings;
            settings.IconUrl = new Uri("https://cdn.rawgit.com/nunit/resources/master/images/icon/nunit_256.png");
            settings.DocsUrl = new Uri("https://github.com/nunit/docs/wiki/Console-Command-Line");
            foreach (var file in System.IO.Directory.EnumerateFiles(payload, "*", System.IO.SearchOption.AllDirectories))
            {
                var relative = System.IO.Path.GetRelativePath(payload, file).Replace('\\', '/');
                if (relative.StartsWith("NUnit.Extension.", StringComparison.OrdinalIgnoreCase) ||
                    relative == "DotnetToolSettings.xml")
                    continue;

                var target = System.IO.Path.GetDirectoryName("tools/" + relative);
                settings.Files.Add(new ChocolateyNuSpecContent { Source = file, Target = target });
            }

            // Include the documentation from the same NUPKG and the Chocolatey verification file.
            foreach (var document in new[] { "README.md", "content/LICENSE.txt", "content/NOTICES.txt" })
                settings.Files.Add(new ChocolateyNuSpecContent
                {
                    Source = System.IO.Path.Combine(directory, document),
                    Target = "tools"
                });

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
