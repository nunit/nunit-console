// Load the recipe
#load nuget:?package=NUnit.Cake.Recipe&version=2.0.0-beta.8
//Comment out above line and uncomment below for local tests of recipe changes
//#load ../NUnit.Cake.Recipe/recipe/*.cake

// Load additional cake files
#load package-tests.cake
#load KnownExtensions.cake
#load test-suites.cake
#load netcore-chocolatey.cake

var testSuiteRunner = new TestSuiteRunner();

// Initialize BuildSettings
BuildSettings.Initialize(
    Context,
    title: "NUnit Console and Engine",
    githubRepository: "nunit-console",
    solutionFile: "NUnitConsole.slnx",
    unitTestRunner: testSuiteRunner,
    exemptFiles: new[] { "Options.cs", "ProcessUtils.cs", "ProcessUtilsTests.cs", "CallerArgumentExpressionAttribute.cs" });

// Installs the V2 driver where the usual extension search doesn't look, for the
// package tests that find it through --extensionDirectory.
Task("InstallV2DriverInExtensionDirectory")
    .Description("Install the V2 driver for the extension directory package tests")
    .Does(() =>
    {
        string directory = BuildSettings.ProjectDirectory + V2_DRIVER_EXTENSION_DIRECTORY;
        CleanDirectory(directory);
        KnownExtensions.NUnitV2Driver.NuGetPackage.Install(directory);
    });

BuildTasks.PackageTask.IsDependentOn("InstallV2DriverInExtensionDirectory");
BuildTasks.PackageTestTask.IsDependentOn("InstallV2DriverInExtensionDirectory");

foreach (string suite in new[] { "Unit", "Integration", "Acceptance", "PendingAcceptance" })
{
    Task("Test" + suite)
        .Description("Run the " + suite + " test suite")
        .IsDependentOn("Build")
        .WithCriteria(() => !CommandLineOptions.NoTests)
        .Does(() => testSuiteRunner.RunSuite(suite));
}

Task("TestAll")
    .Description("Run required regressions and report pending acceptance tests")
    .IsDependentOn("Test")
    .IsDependentOn("TestPendingAcceptance");

//////////////////////////////////////////////////////////////////////
// INDIVIDUAL PACKAGE DEFINITIONS
//////////////////////////////////////////////////////////////////////

var THIS_VERSION = BuildSettings.PackageVersion;
var RUNNER_DESCRIPTION =
      "This package includes the console runner and test engine for version 3 and higher of the NUnit unit-testing framework." +
      "\r\n\nAny extensions, if needed, may be installed as separate packages.";

PackageDefinition NUnitEnginePackage = new NuGetPackage(
    id: "NUnit.Engine",
    source: BuildSettings.SourceDirectory + "NUnitEngine/nunit.engine/nunit.engine.csproj",
    checks: new PackageCheck[]
    {
        HasFiles("LICENSE.txt"),
        HasDirectory("lib/net462").WithFile("nunit.engine.dll"),
        HasDirectory("lib/net10.0").WithFile("nunit.engine.dll"),
        HasDependency("NUnit.Engine.Api"),
        HasDependency("NUnit.Common"),
        HasDependency("NUnit.Extensibility")
    },
    symbols: new PackageCheck[]
    {
        HasDirectory("lib/net462").WithFile("nunit.engine.pdb"),
        HasDirectory("lib/net10.0").WithFile("nunit.engine.pdb")
    });
// TODO: Revise AgentSelector and reinstate tests
//testRunner: new AgentSelector(
//    BuildSettings.NuGetTestDirectory + $"NUnit.Engine.{BuildSettings.PackageVersion}/agents"),
//tests: EngineTests),

// NUnit.ConsoleRunner uses a nuspec file to specify the bundled pluggable agents
var olderAgentPackageTest = new PackageTest(1, "OlderNet80AgentCompatibility")
{
    Description = "Run the packaged Console with the .NET 8 agent built against Engine API beta.101",
    Arguments = "testdata/net8.0/mock-assembly.dll",
    ExpectedResult = new MockAssemblyExpectedResult(".NETCoreApp,Version=v8.0"),
    ExpectedOutput = new[]
    {
        Contains("SelectedAgentName: |Net80AgentLauncher|"),
        Contains("SelectedAgentType: |LocalProcess|")
    },
    TestRunner = new OlderNet80AgentPackageTester()
};

PackageDefinition NUnitConsoleRunnerNuGetPackage = new NuGetPackage(
    id: "NUnit.ConsoleRunner",
    source: BuildSettings.NuGetDirectory + "runners/NUnit.ConsoleRunner.nuspec",
    description: RUNNER_DESCRIPTION,
    checks: new PackageCheck[] {
        HasFiles("LICENSE.txt", "NOTICES.txt", "nunit_256.png"),
        HasDirectory("tools").WithFiles("nunit-console.exe", "nunit-console.exe.config", "nunit.engine.api.dll", "nunit.extensibility.dll", "nunit.extensibility.api.dll", "nunit.common.dll", "nunit.engine.dll", "testcentric.metadata.dll"),
        HasDependencies(KnownExtensions.BundledNuGetAgents)
    },
    testRunner: new ConsoleRunnerSelfTester(BuildSettings.NuGetTestDirectory
        + $"NUnit.ConsoleRunner.{BuildSettings.PackageVersion}/tools/nunit-console.exe"),
    tests: StandardRunnerTests.Append(olderAgentPackageTest));

// A dotnet tool can't have dependencies installed beside it, so NUnit.ConsoleRunner.NetCore
// carries the bundled agents itself, each in a NUnit.Extension.* folder beside the runner.
const string NETCORE_TOOL_DIR = ".store/nunit.consolerunner.netcore/**/tools/net10.0/any";

var NUnitConsoleRunnerDotNetToolPackage = new IsolatedDotNetToolPackage(
    id: "NUnit.ConsoleRunner.NetCore",
    source: BuildSettings.SourceDirectory + "NUnitConsole/nunit4-netcore-console/nunit4-netcore-console.csproj",
    checks: new PackageCheck[]
    {
        HasFiles("nunit-netcore-console.exe"),
        HasDirectory(NETCORE_TOOL_DIR).WithFiles(
            "nunit-netcore-console.dll", "nunit-netcore-console.dll.config", "nunit-netcore-console.exe",
            "nunit-netcore-console.runtimeconfig.json", "DotnetToolSettings.xml",
            "NUnit.Common.dll", "NUnit.Engine.Api.dll", "nunit.engine.dll",
            "NUnit.Extensibility.Api.dll", "NUnit.Extensibility.dll", "TestCentric.Metadata.dll")
    }.Concat(KnownExtensions.BundledAgents.Select(agent =>
        HasDirectory($"{NETCORE_TOOL_DIR}/{agent.NuGetPackage.Id}/tools/agent").WithFile("nunit.agent.core.dll")))
    .ToArray(),
    testRunner: new ConsoleRunnerSelfTester(IsolatedDotNetToolPackage.InstallDirectory + "nunit-netcore-console.exe"),
    tests: NetCoreRunnerTests);

// The recipe installs the dotnet tool in the same folder as the NuGet packages and keeps
// the agents installed there as dependencies of NUnit.ConsoleRunner. The engine searches
// upwards from the tool for extensions, so it would find those agents and hide any missing
// from the tool itself. This installs the tool, and any extensions its tests need, in a
// folder of its own, empty at the start, as a clean install would be.
//
// The folder is under the system temp folder, not the repository, because the tool store
// adds about 190 characters to the path of each bundled agent. Windows can't start the
// .NET Framework agents from a path much over 250 characters, which a folder inside a
// typical checkout already exceeds. The folder name holds a hash of the checkout's path,
// so builds in different checkouts or worktrees don't share it.
public class IsolatedDotNetToolPackage : DotNetToolPackage
{
    private bool _built;
    // Longest path of an installed exe before we warn. Windows refuses to start an exe
    // whose path reaches 260 characters, and a .NET Framework exe also needs its
    // .exe.config (7 more characters) to stay under that. Other files aren't affected.
    const int EXE_PATH_WARNING_LENGTH = 252;

    public static string InstallDirectory { get; } = GetInstallDirectory();

    private static string GetInstallDirectory()
    {
        using (var sha = System.Security.Cryptography.SHA256.Create())
        {
            var bytes = sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(
                System.IO.Path.GetFullPath(BuildSettings.ProjectDirectory).ToLowerInvariant()));
            var hash = BitConverter.ToString(bytes, 0, 3).Replace("-", "").ToLowerInvariant();
            return System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"nunit-tool-{hash}")
                .Replace('\\', '/') + "/";
        }
    }

    public IsolatedDotNetToolPackage(
        string id, string source, IPackageTestRunner testRunner = null,
        PackageCheck[] checks = null, IEnumerable<PackageTest> tests = null)
    : base(id, source, testRunner: testRunner, checks: checks, tests: tests) { }

    public override string PackageInstallDirectory => InstallDirectory;
    public override string ExtensionInstallDirectory => InstallDirectory;

    public override void BuildPackage()
    {
        if (_built)
            return;

        base.BuildPackage();
        _built = true;
    }

    public override void InstallPackage()
    {
        if (System.IO.Directory.Exists(InstallDirectory))
            System.IO.Directory.Delete(InstallDirectory, recursive: true);

        base.InstallPackage();

        var longest = System.IO.Directory
            .EnumerateFiles(InstallDirectory, "*.exe", System.IO.SearchOption.AllDirectories)
            .Select(System.IO.Path.GetFullPath)
            .OrderByDescending(path => path.Length)
            .First();
        Console.WriteLine($"Longest installed exe path: {longest.Length} characters");
        if (longest.Length > EXE_PATH_WARNING_LENGTH)
            Console.WriteLine($"WARNING: {longest} is {longest.Length} characters long. " +
                "Windows may be unable to start the .NET Framework agents. Use a shorter TEMP folder.");
    }
}

// The chocolatey console runner holds the same assemblies as the NuGet runner, whose
// package tests already cover them. Its own tests cover only what is specific to it:
// one run per bundled agent, the x86 path, an extension installed from Chocolatey and a
// framework driver installed from Chocolatey, which the agent must find by its package prefix.
static readonly string[] ChocolateyRunnerTests = {
    "Net462Test", "Net80Test", "Net90Test", "Net10Test", "Net11Test",
    "Net462X86Test", "TeamCityListenerTest_Net462", "V2FrameworkDriverTest" };

// The chocolatey console runner has to follow special chocolatey conventions.
PackageDefinition NUnitConsoleRunnerChocolateyPackage = new ChocolateyPackage(
    id: "nunit-console-runner",
    description: RUNNER_DESCRIPTION,
    packageContent: new PackageContent()
        .WithDirectories(
            new DirectoryContent("tools").WithFiles(
                "../../LICENSE.txt", "../../NOTICES.txt", "../../choco/VERIFICATION.txt",
                "net462/nunit-console.exe", "net462/nunit-console.exe.config",
                "net462/nunit.engine.dll", "net462/nunit.extensibility.dll", "net462/nunit.extensibility.api.dll",
                "net462/nunit.common.dll", "net462/nunit.engine.api.dll", "net462/testcentric.metadata.dll") )
        .WithDependencies(KnownExtensions.BundledChocolateyAgents),
    // Keeping separate check for dependencies until PackageContent automatic verification handles them
    checks: new PackageCheck[] {
        HasDependencies(KnownExtensions.BundledChocolateyAgents)
    },
    testRunner: new ConsoleRunnerSelfTester(BuildSettings.ChocolateyTestDirectory
        + $"nunit-console-runner.{BuildSettings.ChocolateyPackageVersion}/tools/nunit-console.exe"),
    tests: StandardRunnerTests.Where(test => ChocolateyRunnerTests.Contains(test.Name)));

PackageDefinition NUnitNetCoreConsoleRunnerChocolateyPackage = new NetCoreChocolateyPackage(
    NUnitConsoleRunnerDotNetToolPackage,
    description: RUNNER_DESCRIPTION,
    testRunner: new ConsoleRunnerSelfTester(BuildSettings.ChocolateyTestDirectory
        + $"nunit-console-runner-netcore.{BuildSettings.ChocolateyPackageVersion}/tools/nunit-netcore-console.exe"),
    tests: NetCoreRunnerTests.Where(test => ChocolateyRunnerTests.Contains(test.Name)));

// Add all packages to BuildSettings in order they should be build.
// Dependencies must precede all the packages that depend on them.
BuildSettings.Packages.AddRange(new PackageDefinition[] {
    NUnitEnginePackage,
    NUnitConsoleRunnerNuGetPackage,
    NUnitConsoleRunnerDotNetToolPackage
});

// The Chocolatey runner depends on agent packages at versions that are on MyGet but
// not yet on the Chocolatey community feed, so a copy published there could not be
// installed. IsPublishToChocolateyEnabled only looks at the branch and the tag, so the
// package is left out of the runs where it is true (tagged releases on main) and is
// built, tested and pushed to MyGet in all others. Remove this condition once the
// agents are on the community feed.
if (!BuildSettings.IsPublishToChocolateyEnabled)
{
    BuildSettings.Packages.Add(NUnitConsoleRunnerChocolateyPackage);
    BuildSettings.Packages.Add(NUnitNetCoreConsoleRunnerChocolateyPackage);
}

Task("BuildPackages")
    .Description("Just build packages, without installing or running package tests")
    .IsDependentOn("Build")
    .Does(() =>
    {
        foreach (var package in BuildSettings.Packages)
            package.BuildPackage();
    });

//////////////////////////////////////////////////////////////////////
// CONSOLE PACKAGE TEST RUNNER
//////////////////////////////////////////////////////////////////////

// Use the console runner we just built to run package tests
public class ConsoleRunnerSelfTester : TestRunner, IPackageTestRunner
{
    private string _executablePath;

    public ConsoleRunnerSelfTester(string executablePath)
    {
        _executablePath = executablePath;
    }

    public int RunPackageTest(string arguments, bool redirectOutput)
    {
        Console.WriteLine($"Running package test with arguments {arguments}");
        return base.RunPackageTest(_executablePath, new ProcessSettings() { Arguments = arguments, RedirectStandardOutput = redirectOutput });
    }
}

/// <summary>
/// Runs the packaged Console with a fixed older agent outside the layout
/// containing the Console's normal agent dependencies.
/// </summary>
public class OlderNet80AgentPackageTester : TestRunner, IPackageTestRunner
{
    private const string AgentPackageId = "NUnit.Extension.Net80PluggableAgent";
    private const string AgentVersion = "4.1.4";

    public int RunPackageTest(string arguments, bool redirectOutput)
    {
        var layout = BuildSettings.NuGetResultDirectory + "NUnit.ConsoleRunner/OlderNet80AgentCompatibility/layout/";
        var tools = layout + "console";
        var packagedTools = BuildSettings.NuGetTestDirectory + $"NUnit.ConsoleRunner.{BuildSettings.PackageVersion}/tools";
        Context.CopyDirectory(packagedTools, tools);
        new PackageReference(AgentPackageId, AgentVersion).Install(layout);

        var agentTools = layout + $"{AgentPackageId}.{AgentVersion}/tools";
        var hostApi = System.Reflection.AssemblyName.GetAssemblyName(tools + "/NUnit.Engine.Api.dll");
        foreach (var directory in new[] { "net462", "agent" })
        {
            var path = $"{agentTools}/{directory}/NUnit.Engine.Api.dll";
            var agentApi = System.Reflection.AssemblyName.GetAssemblyName(path);
            var productVersion = System.Diagnostics.FileVersionInfo.GetVersionInfo(path).ProductVersion;
            if (agentApi.FullName != hostApi.FullName || hostApi.Version != new Version(4, 0, 0, 0) ||
                !productVersion.StartsWith("4.0.0-beta.101+", StringComparison.Ordinal))
                throw new InvalidOperationException($"Unexpected Engine API identity in {path}.");
        }

        var executable = tools + "/nunit-console.exe";
        var launcher = System.IO.Path.GetFullPath(agentTools + "/net462/nunit-agent-launcher-net80.dll");
        if (base.RunPackageTest(executable, "--list-extensions", true) != 0 ||
            Output is null || !Output.Contains("Path: " + launcher, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"The packaged Console did not discover the pinned launcher at {launcher}.");

        return base.RunPackageTest(executable, arguments, redirectOutput);
    }
}

//////////////////////////////////////////////////////////////////////
// EXECUTION
//////////////////////////////////////////////////////////////////////

Build.Run()
