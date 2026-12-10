// Load the recipe
#load nuget:?package=NUnit.Cake.Recipe&version=2.0.0-beta.6
//Comment out above line and uncomment below for local tests of recipe changes
//#load ../NUnit.Cake.Recipe/recipe/*.cake

// Load additional cake files
#load package-tests.cake
#load KnownExtensions.cake
#load test-suites.cake

var testSuiteRunner = new TestSuiteRunner();

// Initialize BuildSettings
BuildSettings.Initialize(
    Context,
    title: "NUnit Console and Engine",
    githubRepository: "nunit-console",
    solutionFile: "NUnitConsole.slnx",
    unitTestRunner: testSuiteRunner,
    exemptFiles: new[] { "Options.cs", "ProcessUtils.cs", "ProcessUtilsTests.cs", "CallerArgumentExpressionAttribute.cs" });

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
    tests: StandardRunnerTests);

PackageDefinition NUnitConsoleRunnerDotNetToolPackage = new DotNetToolPackage(
    id: "NUnit.ConsoleRunner.NetCore",
    source: BuildSettings.SourceDirectory + "NUnitConsole/nunit4-netcore-console/nunit4-netcore-console.csproj",
    checks: new PackageCheck[]
    {
        HasFiles("nunit.exe"),
        HasDirectory(".store/nunit.consolerunner.netcore/**/tools/net10.0/any").WithFiles(
            "nunit-netcore-console.dll", "nunit-netcore-console.dll.config", "nunit-netcore-console.exe",
            "nunit-netcore-console.runtimeconfig.json", "DotnetToolSettings.xml",
            "NUnit.Common.dll", "NUnit.Engine.Api.dll", "nunit.engine.dll", 
            "NUnit.Extensibility.Api.dll", "NUnit.Extensibility.dll", "TestCentric.Metadata.dll"),
        // TODO: Fix recipe so dependency check works for DotNetToolPackage. Issue #141
        //HasDependencies(KnownExtensions.BundledNuGetAgents)
    },
    testRunner: new ConsoleRunnerSelfTester(BuildSettings.NuGetTestDirectory + "nunit.exe"),
    tests: NetCoreRunnerTests);

// The chocolatey console runner has to follow special chocolatey conventions.
// Its package tests leave out those needing the V2 result writer, which has no
// chocolatey package at the version we test.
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
        + $"nunit-console-runner.{BuildSettings.PackageVersion}/tools/nunit-console.exe"),
    tests: StandardRunnerTests.Where(test => !test.ExtensionsNeeded.Contains(KnownExtensions.NUnitV2ResultWriter)));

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
    BuildSettings.Packages.Add(NUnitConsoleRunnerChocolateyPackage);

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

//////////////////////////////////////////////////////////////////////
// EXECUTION
//////////////////////////////////////////////////////////////////////

Build.Run()
