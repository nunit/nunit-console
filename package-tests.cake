// Tests run for all runner packages except NETCORE runner
var StandardRunnerTests = new List<PackageTest>();

// Tests run for the NETCORE runner package
var NetCoreRunnerTests = new List<PackageTest>();

// Tests run for both runner packages
var BothRunnerTests = new ListWrapper(StandardRunnerTests, NetCoreRunnerTests);

//////////////////////////////////////////////////////////////////////
// RUN MOCK-ASSEMBLY UNDER EACH RUNTIME
//////////////////////////////////////////////////////////////////////

BothRunnerTests.Add(new PackageTest(1, "Net462Test")
{
    Description = "Run mock-assembly.dll under .NET 4.6.2",
    Arguments = "testdata/net462/mock-assembly.dll",
    ExpectedResult = new MockAssemblyExpectedResult(".NETFramework,Version=v4.6.2")
});

BothRunnerTests.Add(new PackageTest(1, "Net11Test")
{
    Description = "Run mock-assembly.dll under .NET 11.0",
    Arguments = "testdata/net11.0/mock-assembly.dll",
    ExpectedResult = new MockAssemblyExpectedResult(".NETCoreApp,Version=v11.0")
});

BothRunnerTests.Add(new PackageTest(1, "Net10Test")
{
    Description = "Run mock-assembly.dll under .NET 10.0",
    Arguments = "testdata/net10.0/mock-assembly.dll",
    ExpectedResult = new MockAssemblyExpectedResult(".NETCoreApp,Version=v10.0")
});

BothRunnerTests.Add(new PackageTest(1, "Net90Test")
{
    Description = "Run mock-assembly.dll under .NET 9.0",
    Arguments = "testdata/net9.0/mock-assembly.dll",
    ExpectedResult = new MockAssemblyExpectedResult(".NETCoreApp,Version=v9.0")
});

BothRunnerTests.Add(new PackageTest(1, "Net80Test")
{
    Description = "Run mock-assembly.dll under .NET 8.0",
    Arguments = "testdata/net8.0/mock-assembly.dll",
    ExpectedResult = new MockAssemblyExpectedResult(".NETCoreApp,Version=v8.0")
});

BothRunnerTests.Add(new PackageTest(1, "Net70Test")
{
    Description = "Run mock-assembly.dll under .NET 7.0",
    Arguments = "testdata/net7.0/mock-assembly.dll",
    ExpectedResult = new MockAssemblyExpectedResult(".NETCoreApp,Version=v7.0")
});

BothRunnerTests.Add(new PackageTest(1, "Net60Test")
{
    Description = "Run mock-assembly.dll under .NET 6.0",
    Arguments = "testdata/net6.0/mock-assembly.dll",
    ExpectedResult = new MockAssemblyExpectedResult(".NETCoreApp,Version=v6.0")
});

//////////////////////////////////////////////////////////////////////
// INPROCESS TESTS
//////////////////////////////////////////////////////////////////////

// The in-process agent runs in the runner's own process, so only the .NET 10 runner can
// use it for a net10.0 assembly. Its result must show that the in-process agent was used.
NetCoreRunnerTests.Add(new PackageTest(1, "Net10InProcessTest")
{
    Description = "Run mock-assembly.dll under .NET 10.0 using the in-process agent",
    Arguments = "testdata/net10.0/mock-assembly.dll --inprocess",
    ExpectedResult = new MockAssemblyExpectedResult(".NETCoreApp,Version=v10.0")
    {
        Assemblies = new[] { new ExpectedAssemblyResult("mock-assembly.dll", ".NETCoreApp,Version=v10.0", "InProcessAgent") }
    }
});

// Assemblies using versions of .NET Core should also run in-process using the in-process agent.
NetCoreRunnerTests.Add(new PackageTest(1, "Net60InProcessTest")
{
    Description = "Run .NET 6.0 mock-assembly.dll under .NET 10.0 using the in-process agent",
    Arguments = "testdata/net6.0/mock-assembly.dll --inprocess",
    ExpectedResult = new MockAssemblyExpectedResult(".NETCoreApp,Version=v10.0")
    {
        Assemblies = new[] { new ExpectedAssemblyResult("mock-assembly.dll", ".NETCoreApp,Version=v6.0", "InProcessAgent") }
    }
});

// Likewise, only the .NET Framework runner can run a net462 assembly in-process.
StandardRunnerTests.Add(new PackageTest(1, "Net462InProcessTest")
{
    Description = "Run mock-assembly.dll under .NET 4.6.2 using the in-process agent",
    Arguments = "testdata/net462/mock-assembly.dll --inprocess",
    ExpectedResult = new MockAssemblyExpectedResult(".NETFramework,Version=v4.6.2")
    {
        Assemblies = new[] { new ExpectedAssemblyResult("mock-assembly.dll", ".NETFramework,Version=v4.6.2", "InProcessAgent") }
    }
});

// Several assemblies run in-process, each with its own in-process agent.
NetCoreRunnerTests.Add(new PackageTest(1, "Net10PlusNet80InProcessTest")
{
    Description = "Run .NET 10.0 and 8.0 mock-assembly.dll together using the in-process agent",
    Arguments = "testdata/net10.0/mock-assembly.dll testdata/net8.0/mock-assembly.dll --inprocess",
    ExpectedResult = new MockAssemblyExpectedResult(".NETCoreApp,Version=v10.0", ".NETCoreApp,Version=v8.0")
    {
        Assemblies = new[] {
            new ExpectedAssemblyResult("mock-assembly.dll", ".NETCoreApp,Version=v10.0", "InProcessAgent"),
            new ExpectedAssemblyResult("mock-assembly.dll", ".NETCoreApp,Version=v8.0", "InProcessAgent") }
    }
});

StandardRunnerTests.Add(new PackageTest(1, "Net462PlusNet462InProcessTest")
{
    Description = "Run two copies of .NET 4.6.2 mock-assembly.dll together using the in-process agent",
    Arguments = "testdata/net462/mock-assembly.dll testdata/net462/mock-assembly.dll --inprocess",
    ExpectedResult = new MockAssemblyExpectedResult(".NETFramework,Version=v4.6.2", ".NETFramework,Version=v4.6.2")
    {
        Assemblies = new[] {
            new ExpectedAssemblyResult("mock-assembly.dll", ".NETFramework,Version=v4.6.2", "InProcessAgent"),
            new ExpectedAssemblyResult("mock-assembly.dll", ".NETFramework,Version=v4.6.2", "InProcessAgent") }
    }
});

// Exploring in-process must discover every assembly. Each copy of mock-assembly lists FailingTest once.
// mock-assembly contains BadFixture, which is not runnable, so exploring it returns INVALID_TEST_FIXTURE, as a run does.
NetCoreRunnerTests.Add(new PackageTest(1, "Net10InProcessExploreTest")
{
    Description = "Explore .NET 10.0 mock-assembly.dll using the in-process agent",
    Arguments = "testdata/net10.0/mock-assembly.dll --inprocess --explore",
    ExpectedOutput = new[] { Contains("NUnit.TestData.Assemblies.MockTestFixture.FailingTest", exactly: 1) },
    ExpectedReturnCode = -4
});

NetCoreRunnerTests.Add(new PackageTest(1, "Net10PlusNet80InProcessExploreTest")
{
    Description = "Explore .NET 10.0 and 8.0 mock-assembly.dll together using the in-process agent",
    Arguments = "testdata/net10.0/mock-assembly.dll testdata/net8.0/mock-assembly.dll --inprocess --explore",
    ExpectedOutput = new[] { Contains("NUnit.TestData.Assemblies.MockTestFixture.FailingTest", exactly: 2) },
    ExpectedReturnCode = -4
});

StandardRunnerTests.Add(new PackageTest(1, "Net462InProcessExploreTest")
{
    Description = "Explore .NET 4.6.2 mock-assembly.dll using the in-process agent",
    Arguments = "testdata/net462/mock-assembly.dll --inprocess --explore",
    ExpectedOutput = new[] { Contains("NUnit.TestData.Assemblies.MockTestFixture.FailingTest", exactly: 1) },
    ExpectedReturnCode = -4
});

StandardRunnerTests.Add(new PackageTest(1, "Net462PlusNet462InProcessExploreTest")
{
    Description = "Explore two copies of .NET 4.6.2 mock-assembly.dll together using the in-process agent",
    Arguments = "testdata/net462/mock-assembly.dll testdata/net462/mock-assembly.dll --inprocess --explore",
    ExpectedOutput = new[] { Contains("NUnit.TestData.Assemblies.MockTestFixture.FailingTest", exactly: 2) },
    ExpectedReturnCode = -4
});

BothRunnerTests.Add(new PackageTest(1, "InProcessPlusX86IsNotAccepted")
{
    Description = "Specifying --inprocess and --x86 is invalid",
    Arguments = "dummy.dll --inprocess --x86",
    ExpectedReturnCode = -1
});

//////////////////////////////////////////////////////////////////////
// RUN MOCK-ASSEMBLY-X86 UNDER EACH RUNTIME
//////////////////////////////////////////////////////////////////////

const string DOTNET_EXE_X86 = @"C:\Program Files (x86)\dotnet\dotnet.exe";
// TODO: Remove the limitation to Windows
bool dotnetX86Available = IsRunningOnWindows() && System.IO.File.Exists(DOTNET_EXE_X86);

// X86 is always available for .NET Framework
BothRunnerTests.Add(new PackageTest(1, "Net462X86Test")
{
    Description = "Run mock-assembly-x86.dll under .NET 4.6.2",
    Arguments = "testdata/net462/mock-assembly-x86.dll",
    ExpectedResult = new MockAssemblyX86ExpectedResult(".NETFramework,Version=v4.6.2")
});

if (dotnetX86Available)
{
    BothRunnerTests.Add(new PackageTest(1, "Net80X86Test")
    {
        Description = "Run mock-assembly-x86.dll under .NET 8.0",
        Arguments = "testdata/net8.0/mock-assembly-x86.dll",
        ExpectedResult = new MockAssemblyX86ExpectedResult(".NETCoreApp,Version=v8.0")
    });

    BothRunnerTests.Add(new PackageTest(1, "Net10X86Test")
    {
        Description = "Run mock-assembly-x86.dll under .NET 10.0",
        Arguments = "testdata/net10.0/mock-assembly-x86.dll",
        ExpectedResult = new MockAssemblyX86ExpectedResult(".NETCoreApp,Version=v10.0")
    });

    // TODO: Make tests run on all build platforms
    if (!BuildSystem.IsRunningOnGitHubActions)
    {
        BothRunnerTests.Add(new PackageTest(1, "Net90X86Test")
        {
            Description = "Run mock-assembly-x86.dll under .NET 9.0",
            Arguments = "testdata/net9.0/mock-assembly-x86.dll",
            ExpectedResult = new MockAssemblyX86ExpectedResult(".NETCoreApp,Version=v9.0")
        });

        BothRunnerTests.Add(new PackageTest(1, "Net70X86Test")
        {
            Description = "Run mock-assembly-x86.dll under .NET 7.0",
            Arguments = "testdata/net7.0/mock-assembly-x86.dll",
            ExpectedResult = new MockAssemblyX86ExpectedResult(".NETCoreApp,Version=v7.0")
        });

        BothRunnerTests.Add(new PackageTest(1, "Net60X86Test")
        {
            Description = "Run mock-assembly-x86.dll under .NET 6.0",
            Arguments = "testdata/net6.0/mock-assembly-x86.dll",
            ExpectedResult = new MockAssemblyX86ExpectedResult(".NETCoreApp,Version=v6.0")
        });

    }
}

//////////////////////////////////////////////////////////////////////
// RUN MULTIPLE COPIES OF MOCK-ASSEMBLY
//////////////////////////////////////////////////////////////////////

// TODO: Remove agents arg when current bug is fixed.

BothRunnerTests.Add(new PackageTest(1, "Net462PlusNet462Test")
{
    Description = "Run two copies of mock-assembly together",
    Arguments = "testdata/net462/mock-assembly.dll testdata/net462/mock-assembly.dll",
    ExpectedResult = new MockAssemblyExpectedResult(".NETFramework,Version=v4.6.2", ".NETFramework,Version=v4.6.2")
});

BothRunnerTests.Add(new PackageTest(1, "Net60PlusNet80PlusNet10Test")
{
    Description = "Run mock-assembly under .NET6.0, 8.0 and 10.0 together",
    Arguments = "testdata/net6.0/mock-assembly.dll testdata/net8.0/mock-assembly.dll testdata/net10.0/mock-assembly.dll",
    ExpectedResult = new MockAssemblyExpectedResult(".NETCoreApp,Version=v6.0", ".NETCoreApp,Version=v8.0", ".NETCoreApp,Version=v10.0")
});

BothRunnerTests.Add(new PackageTest(1, "Net462PlusNet60Test")
{
    Description = "Run mock-assembly under .Net Framework 4.6.2 and .Net 6.0 together",
    Arguments = "testdata/net462/mock-assembly.dll testdata/net6.0/mock-assembly.dll",
    ExpectedResult = new MockAssemblyExpectedResult(".NETFramework,Version=v4.6.2", ".NETCoreApp,Version=v6.0")
});

//////////////////////////////////////////////////////////////////////
// TEST WITH MISSING AND INVALID FILES
//////////////////////////////////////////////////////////////////////

BothRunnerTests.Add(new PackageTest(1, "NonExistentTest")
{
    Description = "Run non-existent unknown.dll",
    Arguments = "unknown.dll",
    ExpectedResult = new ExpectedResult("Failed:Invalid")
    {
        Assemblies = new[] { new ExpectedAssemblyResult("unknown.dll") }
    }
});

BothRunnerTests.Add(new PackageTest(1, "InValidFileTypeTest")
{
    Description = "Run file with an invalid file type",
    Arguments = "testdata/net462/mock-assembly.pdb",
    ExpectedResult = new ExpectedResult("Failed:Invalid")
    {
        Assemblies = new[] { new ExpectedAssemblyResult("mock-assembly.pdb") }
    }
});

BothRunnerTests.Add(new PackageTest(1, "Net462PlusNonExistentTest")
{
    Description = "Run mock-assembly and non-existent unknown.dll together",
    Arguments = "testdata/net462/mock-assembly.dll unknown.dll",
    ExpectedResult = new ExpectedResult("Failed:Invalid")
    {
        Assemblies = new[] { new ExpectedAssemblyResult("mock-assembly.dll"), new ExpectedAssemblyResult("unknown.dll") }
    }
});

//////////////////////////////////////////////////////////////////////
// TEST OLDER VERSIONS OF NUNIT SWITCHING API IF NEEDED
//////////////////////////////////////////////////////////////////////

BothRunnerTests.Add(new PackageTest(1, "NUnit30Test")
{
    Description = "Run a test under NUnit 3.0 using 2009 API",
    Arguments = "testdata/NUnit3.0/net462/NUnit3.0.dll",
    ExpectedResult = new ExpectedResult("Passed")
    {
        Assemblies = new[] { new ExpectedAssemblyResult("NUnit3.0.dll", ".NETFramework,Version=v4.6.2") }
    }
});

BothRunnerTests.Add(new PackageTest(1, "NUnit301Test")
{
    Description = "Run a test under NUnit 3.0.1 using 2009 API",
    Arguments = "testdata/NUnit3.0.1/net462/NUnit3.0.1.dll",
    ExpectedResult = new ExpectedResult("Passed")
    {
        Assemblies = new[] { new ExpectedAssemblyResult("NUnit3.0.1.dll", ".NETFramework,Version=v4.6.2") }
    }
});

BothRunnerTests.Add(new PackageTest(1, "NUnit32Test")
{
    Description = "Run a test under NUnit 3.2 using 20018 API",
    Arguments = "testdata/NUnit3.2/net462/NUnit3.2.dll",
    ExpectedResult = new ExpectedResult("Passed")
    {
        Assemblies = new[] { new ExpectedAssemblyResult("NUnit3.2.dll", ".NETFramework,Version=v4.6.2") }
    }
});

BothRunnerTests.Add(new PackageTest(1, "NUnit310Test")
{
    Description = "Run a test under NUnit 3.10 using 2018 API",
    Arguments = "testdata/NUnit3.10/net462/NUnit3.10.dll",
    ExpectedResult = new ExpectedResult("Passed")
    {
        Assemblies = new[] { new ExpectedAssemblyResult("NUnit3.10.dll", ".NETFramework,Version=v4.6.2") }
    }
});

//////////////////////////////////////////////////////////////////////
// ASP.NETCORE TESTS
//////////////////////////////////////////////////////////////////////

BothRunnerTests.Add(new PackageTest(1, "Net60AspNetCoreTest")
{
    Description = "Run test using AspNetCore targeting .NET 6.0",
    Arguments = "testdata/net6.0/aspnetcore-test.dll",
    ExpectedResult = new ExpectedResult("Passed")
    {
        Total = 2,
        Passed = 2,
        Failed = 0,
        Warnings = 0,
        Inconclusive = 0,
        Skipped = 0,
        Assemblies = new ExpectedAssemblyResult[] { new ExpectedAssemblyResult("aspnetcore-test.dll", ".NETCoreApp,Version=v6.0") }
    }
});

BothRunnerTests.Add(new PackageTest(1, "Net80AspNetCoreTest")
{
    Description = "Run test using AspNetCore targeting .NET 8.0",
    Arguments = "testdata/net8.0/aspnetcore-test.dll",
    ExpectedResult = new ExpectedResult("Passed")
    {
        Total = 2,
        Passed = 2,
        Failed = 0,
        Warnings = 0,
        Inconclusive = 0,
        Skipped = 0,
        Assemblies = new ExpectedAssemblyResult[] { new ExpectedAssemblyResult("aspnetcore-test.dll", ".NETCoreApp,Version=v8.0") }
    }
});

BothRunnerTests.Add(new PackageTest(1, "Net90AspNetCoreTest")
{
    Description = "Run test using AspNetCore targeting .NET 9.0",
    Arguments = "testdata/net9.0/aspnetcore-test.dll",
    ExpectedResult = new ExpectedResult("Passed")
    {
        Total = 2,
        Passed = 2,
        Failed = 0,
        Warnings = 0,
        Inconclusive = 0,
        Skipped = 0,
        Assemblies = new ExpectedAssemblyResult[] { new ExpectedAssemblyResult("aspnetcore-test.dll", ".NETCoreApp,Version=v9.0") }
    }
});

BothRunnerTests.Add(new PackageTest(1, "Net10AspNetCoreTest")
{
    Description = "Run test using AspNetCore targeting .NET 10.0",
    Arguments = "testdata/net10.0/aspnetcore-test.dll",
    ExpectedResult = new ExpectedResult("Passed")
    {
        Total = 2,
        Passed = 2,
        Failed = 0,
        Warnings = 0,
        Inconclusive = 0,
        Skipped = 0,
        Assemblies = new ExpectedAssemblyResult[] { new ExpectedAssemblyResult("aspnetcore-test.dll", ".NETCoreApp,Version=v10.0") }
    }
});

//////////////////////////////////////////////////////////////////////
// WINDOWS FORMS TESTS
//////////////////////////////////////////////////////////////////////

BothRunnerTests.Add(new PackageTest(1, "Net60WindowsFormsTest")
{
    Description = "Run test using windows forms under .NET 6.0",
    Arguments = "testdata/net6.0-windows/windows-test.dll",
    ExpectedResult = new ExpectedResult("Passed")
    {
        Total = 2,
        Passed = 2,
        Failed = 0,
        Warnings = 0,
        Inconclusive = 0,
        Skipped = 0,
        Assemblies = new ExpectedAssemblyResult[] { new ExpectedAssemblyResult("windows-test.dll", ".NETCoreApp,Version=v6.0") }
    }
});

BothRunnerTests.Add(new PackageTest(1, "Net80WindowsFormsTest")
{
    Description = "Run test using windows forms under .NET 8.0",
    Arguments = "testdata/net8.0-windows/windows-test.dll",
    ExpectedResult = new ExpectedResult("Passed")
    {
        Total = 2,
        Passed = 2,
        Failed = 0,
        Warnings = 0,
        Inconclusive = 0,
        Skipped = 0,
        Assemblies = new ExpectedAssemblyResult[] { new ExpectedAssemblyResult("windows-test.dll", ".NETCoreApp,Version=v8.0") }
    }
});

BothRunnerTests.Add(new PackageTest(1, "Net90WindowsFormsTest")
{
    Description = "Run test using windows forms under .NET 9.0",
    Arguments = "testdata/net9.0-windows/windows-test.dll",
    ExpectedResult = new ExpectedResult("Passed")
    {
        Total = 2,
        Passed = 2,
        Failed = 0,
        Warnings = 0,
        Inconclusive = 0,
        Skipped = 0,
        Assemblies = new ExpectedAssemblyResult[] { new ExpectedAssemblyResult("windows-test.dll", ".NETCoreApp,Version=v9.0") }
    }
});

BothRunnerTests.Add(new PackageTest(1, "Net10WindowsFormsTest")
{
    Description = "Run test using windows forms under .NET 10.0",
    Arguments = "testdata/net10.0-windows/windows-test.dll",
    ExpectedResult = new ExpectedResult("Passed")
    {
        Total = 2,
        Passed = 2,
        Failed = 0,
        Warnings = 0,
        Inconclusive = 0,
        Skipped = 0,
        Assemblies = new ExpectedAssemblyResult[] { new ExpectedAssemblyResult("windows-test.dll", ".NETCoreApp,Version=v10.0") }
    }
});

//////////////////////////////////////////////////////////////////////
// WPF TESTS
//////////////////////////////////////////////////////////////////////

BothRunnerTests.Add(new PackageTest(1, "Net60WPFTest")
{
    Description = "Run test using WPF under .NET 6.0",
    Arguments = "testdata/net6.0-windows/WpfTest.dll",
    ExpectedResult = new ExpectedResult("Passed") { Assemblies = new[] { new ExpectedAssemblyResult("WpfTest.dll", ".NETCoreApp,Version=v6.0") } }
});

BothRunnerTests.Add(new PackageTest(1, "Net80WPFTest")
{
    Description = "Run test using WPF under .NET 8.0",
    Arguments = "testdata/net8.0-windows/WpfTest.dll",
    ExpectedResult = new ExpectedResult("Passed") { Assemblies = new[] { new ExpectedAssemblyResult("WpfTest.dll", ".NETCoreApp,Version=v8.0") } }
});

BothRunnerTests.Add(new PackageTest(1, "Net90WPFTest")
{
    Description = "Run test using WPF under .NET 9.0",
    Arguments = "testdata/net9.0-windows/WpfTest.dll",
    ExpectedResult = new ExpectedResult("Passed") { Assemblies = new[] { new ExpectedAssemblyResult("WpfTest.dll", ".NETCoreApp,Version=v9.0") } }
});

BothRunnerTests.Add(new PackageTest(1, "Net10WPFTest")
{
    Description = "Run test using WPF under .NET 10.0",
    Arguments = "testdata/net10.0-windows/WpfTest.dll",
    ExpectedResult = new ExpectedResult("Passed") { Assemblies = new[] { new ExpectedAssemblyResult("WpfTest.dll", ".NETCoreApp,Version=v10.0") } }
});

//////////////////////////////////////////////////////////////////////
// TESTS OF EXTENSION LISTING
//////////////////////////////////////////////////////////////////////

// Each runner lists the five bundled agent launchers, plus the one in-process agent for its own
// runtime: Net462InProcessTestAgent for the standard runner, Net10InProcessTestAgent for the
// .NET runner.
BothRunnerTests.Add(new PackageTest(1, "NoExtensionsInstalled")
{
    Description = "List Extensions shows only our agent launchers",
    Arguments = "--list-extensions",
    ExpectedOutput = new[] { Contains("Extension: NUnit.Engine.Agents.", exactly: 6) }
});

StandardRunnerTests.Add(new PackageTest(1, "ExtensionsInstalledFromAddedDirectory")
{
    Description = "List Extensions shows extension from added directory",
    Arguments = "--extensionDirectory fakes/net462 --list-extensions",
    ExpectedOutput = new[] {
        Contains("Extension: NUnit.Engine.Agents.", exactly: 6),
        Contains("Extension: NUnit.Engine.Fakes.", exactly: 9),
        // Version3Extension is made for a version of extensibility before 4.0
        Contains("Status: Error, Disabled", exactly: 1),
        Contains("Error: ExtensibilityVersion '3.4.0' is below the minimum", exactly: 1)
    }
});

NetCoreRunnerTests.Add(new PackageTest(1, "ExtensionsInstalledFromAddedDirectory")
{
    Description = "List Extensions shows extension from added directory",
    Arguments = "--extensionDirectory fakes/netstandard2.0 --list-extensions",
    ExpectedOutput = new[] {
        Contains("Extension: NUnit.Engine.Agents.", exactly: 6),
        Contains("Extension: NUnit.Engine.Fakes.", exactly: 9),
        // Version3Extension is made for a version of extensibility before 4.0
        Contains("Status: Error, Disabled", exactly: 1),
        Contains("Error: ExtensibilityVersion '3.4.0' is below the minimum", exactly: 1)
    }
});

BothRunnerTests.Add(new PackageTest(1, "SpecificExtensionInstalled")
{
    Description = "List Extensions shows V2ResultWriter if we include it as needed",
    Arguments = "--list-extensions",
    ExpectedOutput = new[] { Contains("nunit-v2-result-writer.dll", exactly: 1) },
    ExtensionsNeeded = new[] { KnownExtensions.NUnitV2ResultWriter }
});

//////////////////////////////////////////////////////////////////////
// TEST OF ASSEMBLY RESOLUTION STATISTICS
//////////////////////////////////////////////////////////////////////

BothRunnerTests.Add(new PackageTest(1, "ListResolutionStatistics_Explore")
{
    Description = "Display Assembly resolution statistics with Explore output",
    Arguments = "testdata/net8.0-windows/windows-test.dll --explore:LoadResult.xml --list-resolution-stats",
    ExpectedOutput = new[] {
        Contains("Assembly Resolution Statistics"),
        Contains("windows-test.dll"),
        // Has an entry for each strategy - counts may vary
        Contains("WindowsDesktopStrategy"),
        Contains("TrustedPlatformAssembliesStrategy"),
        Contains("RuntimeLibrariesStrategy"),
        Contains("AspNetCoreStrategy")
    }
});

BothRunnerTests.Add(new PackageTest(1, "ListResolutionStatistics_Run")
{
    Description = "Display Assembly resolution statistics with Run output",
    Arguments = "testdata/net8.0-windows/windows-test.dll --list-resolution-stats",
    ExpectedOutput = new[] {
        Contains("Assembly Resolution Statistics"),
        Contains("windows-test.dll"),
        // Has an entry for each strategy - counts may vary
        Contains("WindowsDesktopStrategy"),
        Contains("TrustedPlatformAssembliesStrategy"),
        Contains("RuntimeLibrariesStrategy"),
        Contains("AspNetCoreStrategy")
    }
});

//////////////////////////////////////////////////////////////////////
// RUN TESTS USING EACH OF OUR EXTENSIONS
//////////////////////////////////////////////////////////////////////

// The fake extensions are built into bin/<config>/fakes. FakeEventListenerExtension
// writes a line to the console for each event it receives.
StandardRunnerTests.Add(new PackageTest(1, "FakeEventListenerTest_Net462")
{
    Description = "V4 listener extension from an added directory receives the events of the run",
    Arguments = "testdata/net462/mock-assembly.dll --extensionDirectory fakes/net462",
    ExpectedResult = new MockAssemblyExpectedResult(".NETFramework,Version=v4.6.2"),
    ExpectedOutput = new[] {
        Contains("EventListener: <start-run", exactly: 1),
        Contains("EventListener: <test-case", atleast: 1),
        Contains("EventListener: <test-run", exactly: 1)
    }
});

StandardRunnerTests.Add(new PackageTest(1, "FakeEventListenerTest_Net10")
{
    Description = "V4 listener extension from an added directory receives the events of the run",
    Arguments = "testdata/net10.0/mock-assembly.dll --extensionDirectory fakes/net462",
    ExpectedResult = new MockAssemblyExpectedResult(".NETCoreApp,Version=v10.0"),
    ExpectedOutput = new[] {
        Contains("EventListener: <start-run", exactly: 1),
        Contains("EventListener: <test-case", atleast: 1),
        Contains("EventListener: <test-run", exactly: 1)
    }
});

NetCoreRunnerTests.Add(new PackageTest(1, "FakeEventListenerTest_Net462")
{
    Description = "V4 listener extension from an added directory receives the events of the run",
    Arguments = "testdata/net462/mock-assembly.dll --extensionDirectory fakes/netstandard2.0",
    ExpectedResult = new MockAssemblyExpectedResult(".NETFramework,Version=v4.6.2"),
    ExpectedOutput = new[] {
        Contains("EventListener: <start-run", exactly: 1),
        Contains("EventListener: <test-case", atleast: 1),
        Contains("EventListener: <test-run", exactly: 1)
    }
});

NetCoreRunnerTests.Add(new PackageTest(1, "FakeEventListenerTest_Net10")
{
    Description = "V4 listener extension from an added directory receives the events of the run",
    Arguments = "testdata/net10.0/mock-assembly.dll --extensionDirectory fakes/netstandard2.0",
    ExpectedResult = new MockAssemblyExpectedResult(".NETCoreApp,Version=v10.0"),
    ExpectedOutput = new[] {
        Contains("EventListener: <start-run", exactly: 1),
        Contains("EventListener: <test-case", atleast: 1),
        Contains("EventListener: <test-run", exactly: 1)
    }
});

//NUnit Project Loader Tests
BothRunnerTests.Add(new PackageTest(1, "NUnitProjectTest1")
{
    Description = "Run NUnit project with mock-assembly.dll built for .NET 4.6.2 and 6.0",
    Arguments = "../../MixedTests.nunit --config=Release",
    ExpectedResult = new MockAssemblyExpectedResult(".NETFramework,Version=v4.6.2", ".NETCoreApp,Version=v6.0"),
    ExtensionsNeeded = new[] { KnownExtensions.NUnitProjectLoader }
});

BothRunnerTests.Add(new PackageTest(1, "NUnitProjectTest2")
{
    Description = "Run NUnit project with mock-assembly.dll built for .NET 6.0 and 8.0",
    Arguments = "../../NetCoreTests.nunit --config=Release",
    ExpectedResult = new MockAssemblyExpectedResult(".NETCoreApp,Version=v6.0", ".NETCoreApp,Version=v8.0"),
    ExtensionsNeeded = new[] { KnownExtensions.NUnitProjectLoader }
});

// V2 Result Writer Tests
BothRunnerTests.Add(new PackageTest(1, "V2ResultWriterTest_Net462")
{
    Description = "Run mock-assembly under .NET 4.6.2 and produce V2 output",
    Arguments = "testdata/net462/mock-assembly.dll --result=TestResult.xml --result=NUnit2TestResult.xml;format=nunit2",
    ExpectedResult = new MockAssemblyExpectedResult(".NETFramework,Version=v4.6.2"),
    // TODO: Check that V2 result file was created
    ExtensionsNeeded = new[] { KnownExtensions.NUnitV2ResultWriter }
});

BothRunnerTests.Add(new PackageTest(1, "V2ResultWriterTest_Net10")
{
    Description = "Run mock-assembly under .NET 10.0 and produce V2 output",
    Arguments = "testdata/net10.0/mock-assembly.dll --result=TestResult.xml --result=NUnit2TestResult.xml;format=nunit2",
    ExpectedResult = new MockAssemblyExpectedResult(".NETCoreApp,Version=v10.0"),
    // TODO: Check that V2 result file was created
    ExtensionsNeeded = new[] { KnownExtensions.NUnitV2ResultWriter }
});

//// VS Project Loader Tests
//StandardRunnerTests.Add(new PackageTest(1, "VSProjectLoaderTest_Project")
//{
//    Description = "Run mock-assembly using the .csproj file",
//    Arguments = "../../src/TestData/mock-assembly/mock-assembly.csproj --config=Release",
//    ExpectedResult = new MockAssemblyExpectedResult("net462", ".NETCoreApp,Version=v3.1", ".NETCoreApp,Version=v6.0", ".NETCoreApp,Version=v7.0", ".NETCoreApp,Version=v8.0"),
//    ExtensionsNeeded = new[] { Extensions.VSProjectLoader }
//});

//StandardRunnerTests.Add(new PackageTest(1, "VSProjectLoaderTest_Solution")
//{
//    Description = "Run mock-assembly using the .sln file",
//    Arguments = "../../src/TestData/TestData.sln --config=Release",
//    ExpectedResult = new ExpectedResult("Failed")
//    {
//        Total = 37 * 5,
//        Passed = 23 * 5,
//        Failed = 5 * 5,
//        Warnings = 1 * 5,
//        Inconclusive = 1 * 5,
//        Skipped = 7 * 5,
//        Assemblies = new ExpectedAssemblyResult[]
//        {
//            new ExpectedAssemblyResult("mock-assembly.dll", ".NETFramework,Version=v4.6.2"),
//            new ExpectedAssemblyResult("mock-assembly.dll", ".NETCoreApp,Version=v3.1"),
//            new ExpectedAssemblyResult("mock-assembly.dll", ".NETCoreApp,Version=v6.0"),
//            new ExpectedAssemblyResult("mock-assembly.dll", ".NETCoreApp,Version=v7.0"),
//            new ExpectedAssemblyResult("mock-assembly.dll", ".NETCoreApp,Version=v8.0"),
//            new ExpectedAssemblyResult("notest-assembly.dll", ".NETFramework,Version=v4.6.2"),
//            new ExpectedAssemblyResult("notest-assembly.dll", ".NETCoreApp,Version=v3.1"),
//            new ExpectedAssemblyResult("notest-assembly.dll", "netstandard-2.0"),
//            new ExpectedAssemblyResult("WpfApp.exe")
//        }
//    },
//    ExtensionsNeeded = new[] { Extensions.VSProjectLoader }
//});

// TeamCity Event Listener Tests
BothRunnerTests.Add(new PackageTest(1, "TeamCityListenerTest_Net462")
{
    Description = "Run mock-assembly with TeamCity enabled",
    Arguments = "testdata/net462/mock-assembly.dll --enable NUnit.Engine.Listeners.TeamCityEventListener",
    ExpectedResult = new MockAssemblyExpectedResult(".NETFramework,Version=v4.6.2"),
    ExpectedOutput = new[] { Contains("##teamcity[", atleast: 1) },
    ExtensionsNeeded = new[] { KnownExtensions.TeamCityEventListener }
});

BothRunnerTests.Add(new PackageTest(1, "TeamCityListenerTest_Net10")
{
    Description = "Run mock-assembly with TeamCity enabled",
    Arguments = "testdata/net10.0/mock-assembly.dll --enable NUnit.Engine.Listeners.TeamCityEventListener",
    ExpectedResult = new MockAssemblyExpectedResult(".NETCoreApp,Version=v10.0"),
    ExpectedOutput = new[] { Contains("##teamcity[", atleast: 1) },
    ExtensionsNeeded = new[] { KnownExtensions.TeamCityEventListener }
});

//////////////////////////////////////////////////////////////////////
// TEST EXTENSIONS FROM NUNIT/NUNIT-TEST-EXTENSIONS
//////////////////////////////////////////////////////////////////////

// Each extension does something small that shows up in the console output.
// Extensions stay installed for the later tests of the same package, so these
// tests check only lines the test extensions write themselves.

var AllTestExtensions = new[]
{
    KnownExtensions.TestEventListener,
    KnownExtensions.TestResultWriter,
    KnownExtensions.TestProjectLoader,
    KnownExtensions.TestService
};

// The engine doesn't start service extensions yet, so for TestService
// being listed is all there is to check.
BothRunnerTests.Add(new PackageTest(1, "TestExtensionsListed")
{
    Description = "List Extensions shows the four test extensions",
    Arguments = "--list-extensions",
    ExpectedOutput = new[] {
        Contains("Extension: NUnit.TestExtensions.", exactly: 4),
        Contains("Extension: NUnit.TestExtensions.TestEventListener", exactly: 1),
        Contains("Extension: NUnit.TestExtensions.TestResultWriter", exactly: 1),
        Contains("Extension: NUnit.TestExtensions.TestProjectLoader", exactly: 1),
        Contains("Extension: NUnit.TestExtensions.TestService", exactly: 1)
    },
    ExtensionsNeeded = AllTestExtensions
});

// TestEventListener is disabled by default and writes a line for each event.
BothRunnerTests.Add(new PackageTest(1, "TestEventListenerTest_Net462")
{
    Description = "Run mock-assembly under .NET 4.6.2 with the test event listener enabled",
    Arguments = "testdata/net462/mock-assembly.dll --enable NUnit.TestExtensions.TestEventListener",
    ExpectedResult = new MockAssemblyExpectedResult(".NETFramework,Version=v4.6.2"),
    ExpectedOutput = new[] {
        Contains("TestEventListener: start-run", exactly: 1),
        Contains("TestEventListener: test-case", atleast: 1),
        Contains("TestEventListener: test-run", exactly: 1)
    },
    ExtensionsNeeded = new[] { KnownExtensions.TestEventListener }
});

BothRunnerTests.Add(new PackageTest(1, "TestEventListenerTest_Net10")
{
    Description = "Run mock-assembly under .NET 10.0 with the test event listener enabled",
    Arguments = "testdata/net10.0/mock-assembly.dll --enable NUnit.TestExtensions.TestEventListener",
    ExpectedResult = new MockAssemblyExpectedResult(".NETCoreApp,Version=v10.0"),
    ExpectedOutput = new[] {
        Contains("TestEventListener: start-run", exactly: 1),
        Contains("TestEventListener: test-case", atleast: 1),
        Contains("TestEventListener: test-run", exactly: 1)
    },
    ExtensionsNeeded = new[] { KnownExtensions.TestEventListener }
});

// Without --enable the listener stays silent.
BothRunnerTests.Add(new PackageTest(1, "TestEventListenerDisabledByDefault")
{
    Description = "Run mock-assembly with the test event listener installed but not enabled",
    Arguments = "testdata/net462/mock-assembly.dll",
    ExpectedResult = new MockAssemblyExpectedResult(".NETFramework,Version=v4.6.2"),
    ExpectedOutput = new[] { DoesNotContain("TestEventListener:") },
    ExtensionsNeeded = new[] { KnownExtensions.TestEventListener }
});

BothRunnerTests.Add(new PackageTest(1, "TestResultWriterTest_Net462")
{
    Description = "Run mock-assembly under .NET 4.6.2 and save a result with the test result writer",
    Arguments = "testdata/net462/mock-assembly.dll --result=TestResult.xml --result=TestSummary.txt;format=test",
    ExpectedResult = new MockAssemblyExpectedResult(".NETFramework,Version=v4.6.2"),
    ExpectedOutput = new[] { Contains("Results (test) saved as", exactly: 1) },
    ExtensionsNeeded = new[] { KnownExtensions.TestResultWriter }
});

BothRunnerTests.Add(new PackageTest(1, "TestResultWriterTest_Net10")
{
    Description = "Run mock-assembly under .NET 10.0 and save a result with the test result writer",
    Arguments = "testdata/net10.0/mock-assembly.dll --result=TestResult.xml --result=TestSummary.txt;format=test",
    ExpectedResult = new MockAssemblyExpectedResult(".NETCoreApp,Version=v10.0"),
    ExpectedOutput = new[] { Contains("Results (test) saved as", exactly: 1) },
    ExtensionsNeeded = new[] { KnownExtensions.TestResultWriter }
});

// TestProject.testproject lists mock-assembly for .NET 4.6.2 and 8.0 under a
// Release and a Debug configuration. The loader writes a line when it loads it.
// BuildSettings isn't initialized yet when this file runs, so the section is
// taken from the command line, with the casing used in the file.
var TestProjectConfiguration = new[] { "Release", "Debug" }.FirstOrDefault(config =>
    string.Equals(config, CommandLineOptions.Configuration.Value, StringComparison.OrdinalIgnoreCase))
    ?? CommandLineOptions.Configuration.Value;

BothRunnerTests.Add(new PackageTest(1, "TestProjectLoaderTest")
{
    Description = "Run a .testproject with mock-assembly built for .NET 4.6.2 and 8.0",
    Arguments = $"../../TestProject.testproject --config={TestProjectConfiguration}",
    ExpectedResult = new MockAssemblyExpectedResult(".NETFramework,Version=v4.6.2", ".NETCoreApp,Version=v8.0"),
    ExpectedOutput = new[] { Contains("TestProjectLoader: load TestProject.testproject", exactly: 1) },
    ExtensionsNeeded = new[] { KnownExtensions.TestProjectLoader }
});

//////////////////////////////////////////////////////////////////////
// NUNIT V2 FRAMEWORK DRIVER
//////////////////////////////////////////////////////////////////////

// The V2 driver is a .NET Framework extension, hosted by the agent that runs the tests.
static ExpectedResult MockAssemblyV2ExpectedResult(string agent = null) => new ExpectedResult("Failed")
{
    Total = 28,
    Passed = 18,
    Failed = 5,
    Warnings = 0,
    Inconclusive = 1,
    Skipped = 4,
    Assemblies = new[] { new ExpectedAssemblyResult("mock-assembly-v2.dll", ".NETFramework,Version=v4.6.2", agent) }
};

// The InstallV2DriverInExtensionDirectory task installs the driver here, where the usual
// extension search doesn't look, so these tests find it only through --extensionDirectory.
// They must come before any test that installs the driver with ExtensionsNeeded, because
// an installed extension stays for the rest of the package's tests.
const string V2_DRIVER_EXTENSION_DIRECTORY = "packages/tests/extension-directory/";

// Relative to the output directory, where the tests run
static string V2DriverInExtensionDirectory =>
    $"../../{V2_DRIVER_EXTENSION_DIRECTORY}NUnit.Extension.NUnitV2Driver.{KnownExtensions.NUnitV2Driver.Version}/tools";

BothRunnerTests.Add(new PackageTest(1, "V2FrameworkDriverInExtensionDirectoryTest")
{
    Description = "Run mock-assembly-v2 using the V2 driver from an extension directory",
    Arguments = $"testdata/nunit2.6.4/net462/mock-assembly-v2.dll --extensionDirectory {V2DriverInExtensionDirectory}",
    ExpectedResult = MockAssemblyV2ExpectedResult()
});

BothRunnerTests.Add(new PackageTest(1, "V2FrameworkDriverInExtensionDirectoryIsListed")
{
    Description = "List the V2 driver from an extension directory as an extension hosted by agents",
    Arguments = $"--extensionDirectory {V2DriverInExtensionDirectory} --list-extensions",
    ExpectedOutput = new[] {
        Contains("Extension Point: /NUnit/Agent/FrameworkDrivers", exactly: 1),
        Contains("Extension: NUnit.Engine.Drivers.NUnit2DriverFactory", exactly: 1) }
});

StandardRunnerTests.Add(new PackageTest(1, "V2FrameworkDriverInProcessTest")
{
    Description = "Run mock-assembly-v2 using the V2 driver in process",
    Arguments = "testdata/nunit2.6.4/net462/mock-assembly-v2.dll --inprocess",
    ExpectedResult = MockAssemblyV2ExpectedResult("InProcessAgent"),
    ExtensionsNeeded = new[] { KnownExtensions.NUnitV2Driver }
});

BothRunnerTests.Add(new PackageTest(1, "V2FrameworkDriverTest")
{
    Description = "Run mock-assembly-v2 using the V2 driver in a .NET Framework agent",
    Arguments = "testdata/nunit2.6.4/net462/mock-assembly-v2.dll",
    ExpectedResult = MockAssemblyV2ExpectedResult(),
    ExtensionsNeeded = new[] { KnownExtensions.NUnitV2Driver }
});

// With the driver disabled, the agent has no driver for the assembly, which is reported
// as not runnable. No tests run, so the overall result is Inconclusive.
BothRunnerTests.Add(new PackageTest(1, "V2FrameworkDriverDisabledTest")
{
    Description = "Run mock-assembly-v2 with the V2 driver disabled",
    Arguments = "testdata/nunit2.6.4/net462/mock-assembly-v2.dll --disable NUnit.Engine.Drivers.NUnit2DriverFactory",
    ExpectedResult = new ExpectedResult("Inconclusive")
    {
        Total = 0,
        Assemblies = new[] { new ExpectedAssemblyResult("mock-assembly-v2.dll") }
    },
    ExtensionsNeeded = new[] { KnownExtensions.NUnitV2Driver }
});

// The .NET runner lists the driver too, although only .NET Framework agents can load it.
BothRunnerTests.Add(new PackageTest(1, "V2FrameworkDriverIsListed")
{
    Description = "List the V2 driver as an extension hosted by agents",
    Arguments = "--list-extensions",
    ExpectedOutput = new[] {
        Contains("Extension Point: /NUnit/Agent/FrameworkDrivers", exactly: 1),
        Contains("Extension: NUnit.Engine.Drivers.NUnit2DriverFactory", exactly: 1) },
    ExtensionsNeeded = new[] { KnownExtensions.NUnitV2Driver }
});

//////////////////////////////////////////////////////////////////////
// SPECIAL CASES
//////////////////////////////////////////////////////////////////////

BothRunnerTests.Add(new PackageTest(1, "InvalidTestNameTest_Net462")
{
    Description = "Ensure we handle invalid test names correctly under .NET 4.6.2",
    Arguments = "testdata/net462/InvalidTestNames.dll",
    ExpectedResult = new ExpectedResult("Passed")
    {
        Assemblies = new ExpectedAssemblyResult[]
        {
            new ExpectedAssemblyResult("InvalidTestNames.dll", ".NETFramework,Version=v4.6.2")
        }
    }
});

BothRunnerTests.Add(new PackageTest(1, "InvalidTestNameTest_Net60")
{
    Description = "Ensure we handle invalid test names correctly under .NET 6.0",
    Arguments = "testdata/net6.0/InvalidTestNames.dll",
    ExpectedResult = new ExpectedResult("Passed")
    {
        Assemblies = new ExpectedAssemblyResult[]
        {
            new ExpectedAssemblyResult("InvalidTestNames.dll", ".NETCoreApp,Version=v6.0")
        }
    }
});

BothRunnerTests.Add(new PackageTest(1, "InvalidTestNameTest_Net80")
{
    Description = "Ensure we handle invalid test names correctly under .NET 8.0",
    Arguments = "testdata/net8.0/InvalidTestNames.dll",
    ExpectedResult = new ExpectedResult("Passed")
    {
        Assemblies = new ExpectedAssemblyResult[]
        {
            new ExpectedAssemblyResult("InvalidTestNames.dll", ".NETCoreApp,Version=v8.0")
        }
    }
});

BothRunnerTests.Add(new PackageTest(1, "InvalidTestNameTest_Net10")
{
    Description = "Ensure we handle invalid test names correctly under .NET 10.0",
    Arguments = "testdata/net10.0/InvalidTestNames.dll",
    ExpectedResult = new ExpectedResult("Passed")
    {
        Assemblies = new ExpectedAssemblyResult[]
        {
            new ExpectedAssemblyResult("InvalidTestNames.dll", ".NETCoreApp,Version=v10.0")
        }
    }
});

BothRunnerTests.Add(new PackageTest(1, "AppContextBaseDirectory_NET80")
{
    Description = "Test Setting the BaseDirectory to match test assembly location under .NET 8.0",
    Arguments = "testdata/net8.0/AppContextTest.dll",
    ExpectedResult = new ExpectedResult("Passed")
    {
        Assemblies = new ExpectedAssemblyResult[] { new ExpectedAssemblyResult("AppContextTest.dll", ".NETCoreApp,Version=v8.0") }
    }
});

BothRunnerTests.Add(new PackageTest(1, "AppContextBaseDirectory_NET10")
{
    Description = "Test Setting the BaseDirectory to match test assembly location under .NET 10.0",
    Arguments = "testdata/net10.0/AppContextTest.dll",
    ExpectedResult = new ExpectedResult("Passed")
    {
        Assemblies = new ExpectedAssemblyResult[] { new ExpectedAssemblyResult("AppContextTest.dll", ".NETCoreApp,Version=v10.0") }
    }
});

BothRunnerTests.Add(new PackageTest(1, "UnmanagedAssemblyTest")
{
    Description = "Attempt to run an unmanaged assembly fails gracefully",
    Arguments = "../../src/TestData/native-assembly/NativeTests.dll",
    ExpectedResult = new ExpectedResult("Failed:Invalid")
    {
        Assemblies = new ExpectedAssemblyResult[] { new ExpectedAssemblyResult("NativeTests.dll", ".NETFramework,Version=v4.6.2") }
    }
});

// NOTE: Tests for NUnit.Engine and NUnit.Agent.Core here are quite limited. At this
// point, the main purpose they serve is to demonstrate that we are ABLE to  run
// the tests without using the console runner.
//
// That's because multiple packages are created by this build script and these tests
// really just repetitions of tests we perform for the console runner package.
// When either of these packages is moved to a separate repository, the tests will
// become more meaningful and will then be expanded.

// Tests for NUnit.Engine package
var EngineTests = new List<PackageTest>()
{
    new PackageTest(1, "Net462AgentTest")
    {
        Description = "Run mock-assembly.dll under .NET 4.6.2",
        Arguments = "testdata/net462/mock-assembly.dll",
        ExpectedResult = new MockAssemblyExpectedResult(".NETFramework,Version=v4.6.2")
    },
    new PackageTest(1, "Net462X86AgentTest")
    {
        Description = "Run mock-assembly-x86.dll under .NET 4.6.2",
        Arguments = "testdata/net462/mock-assembly-x86.dll --x86",
        ExpectedResult = new MockAssemblyX86ExpectedResult(".NETFramework,Version=v4.6.2")
    },
    new PackageTest(1, "Net80AgentTest")
    {
        Description = "Run mock-assembly.dll under .NET 8.0",
        Arguments = "testdata/net8.0/mock-assembly.dll",
        ExpectedResult = new MockAssemblyExpectedResult(".NETCoreApp,Version=v8.0")
    }
};

// Tests for NUnit.Agent.Core package
var AgentCoreTests = new List<PackageTest>()
{
    new PackageTest(1, "Net462AgentTest")
    {
        Description = "Run mock-assembly.dll under .NET 4.6.2",
        Arguments = "testdata/net462/mock-assembly.dll",
        ExpectedResult = new MockAssemblyExpectedResult(".NETFramework,Version=v4.6.2")
    },
    new PackageTest(1, "Net80AgentTest")
    {
        Description = "Run mock-assembly.dll under .NET 8.0",
        Arguments = "testdata/net8.0/mock-assembly.dll",
        ExpectedResult = new MockAssemblyExpectedResult(".NETCoreApp,Version=v8.0")
    }
};

//////////////////////////////////////////////////////////////////////
// WRAPPER ADDS TESTS TO MULTIPLE LISTS
//////////////////////////////////////////////////////////////////////

class ListWrapper
{
    private List<PackageTest>[] _lists;

    public ListWrapper(params List<PackageTest>[] lists)
    {
        _lists = lists;
    }

    public void Add(PackageTest test)
    {
        foreach (var list in _lists)
            list.Add(test);
    }
}

//////////////////////////////////////////////////////////////////////
// GENERATE EXPECTED RESULT FOR MOCK-ASSEMBLY
//////////////////////////////////////////////////////////////////////

class MockAssemblyExpectedResult : ExpectedResult
{
    public MockAssemblyExpectedResult(params string[] runtimes) : base("Failed")
    {
        int nCopies = runtimes.Length;
        Total = 37 * nCopies;
        Passed = 23 * nCopies;
        Failed = 5 * nCopies;
        Warnings = 1 * nCopies;
        Inconclusive = 1 * nCopies;
        Skipped = 7 * nCopies;
        Assemblies = new ExpectedAssemblyResult[nCopies];
        for (int i = 0; i < nCopies; i++)
        {
            string runtime = runtimes[i];
            Assemblies[i] = new ExpectedAssemblyResult("mock-assembly.dll", runtime);
        }
    }
}

class MockAssemblyX86ExpectedResult : MockAssemblyExpectedResult
{
    public MockAssemblyX86ExpectedResult(params string[] runtimes) : base(runtimes)
    {
        for (int i = 0; i < runtimes.Length; i++)
            Assemblies[i] = new ExpectedAssemblyResult("mock-assembly-x86.dll", runtimes[i]);
    }
}
