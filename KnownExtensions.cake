using System.Reflection;

// Static class holding information about known extensions.
public static class KnownExtensions
{
    // Static Variables representing well-known Extensions with the latest tested version
    public static ExtensionSpecifier NUnitV2Driver = new ExtensionSpecifier(
        "NUnit.Extension.NUnitV2Driver", "nunit-extension-nunit-v2-driver", "3.9.0");
    public static ExtensionSpecifier NUnitProjectLoader = new ExtensionSpecifier(
        "NUnit.Extension.NUnitProjectLoader", "nunit-extension-nunit-project-loader", "4.0.0-beta.1");
    public static ExtensionSpecifier VSProjectLoader = new ExtensionSpecifier(
        "NUnit.Extension.VSProjectLoader", "nunit-extension-vs-project-loader", "3.9.0");
    public static ExtensionSpecifier NUnitV2ResultWriter = new ExtensionSpecifier(
        "NUnit.Extension.NUnitV2ResultWriter", "nunit-extension-nunit-v2-result-writer", "4.0.0-beta.2");
    public static ExtensionSpecifier TeamCityEventListener = new ExtensionSpecifier(
        "NUnit.Extension.TeamCityEventListener", "nunit-extension-teamcity-event-listener", "1.0.9");

    // Test extensions from nunit/nunit-test-extensions, used only by the package tests.
    // They are published to MyGet alone, never to nuget.org or chocolatey.org, so the
    // version is a MyGet alpha that must stay on the feed. To change it, make sure the
    // new alpha is kept on MyGet first.
    public static readonly ExtensionSpecifier TestEventListener = new ExtensionSpecifier(
        "NUnit.Extension.TestEventListener", "nunit-extension-test-event-listener", "1.0.0-alpha.4");
    public static readonly ExtensionSpecifier TestResultWriter = new ExtensionSpecifier(
        "NUnit.Extension.TestResultWriter", "nunit-extension-test-result-writer", "1.0.0-alpha.4");
    public static readonly ExtensionSpecifier TestProjectLoader = new ExtensionSpecifier(
        "NUnit.Extension.TestProjectLoader", "nunit-extension-test-project-loader", "1.0.0-alpha.4");
    public static readonly ExtensionSpecifier TestService = new ExtensionSpecifier(
        "NUnit.Extension.TestService", "nunit-extension-test-service", "1.0.0-alpha.4");

    // Pluggable Agents for different target frameworks. Versions specified are the latest
    // production releases of each agent, which can be modified in build.cake
    public static readonly ExtensionSpecifier Net462PluggableAgent = new ExtensionSpecifier(
        "NUnit.Extension.Net462PluggableAgent", "nunit-extension-net462-pluggable-agent", "4.1.5-beta.1");
    public static readonly ExtensionSpecifier Net80PluggableAgent = new ExtensionSpecifier(
        "NUnit.Extension.Net80PluggableAgent", "nunit-extension-net80-pluggable-agent", "4.1.6-beta.1");
    public static readonly ExtensionSpecifier Net90PluggableAgent = new ExtensionSpecifier(
        "NUnit.Extension.Net90PluggableAgent", "nunit-extension-net90-pluggable-agent", "4.1.5-beta.1");
    public static ExtensionSpecifier Net10PluggableAgent = new ExtensionSpecifier(
        "NUnit.Extension.Net10PluggableAgent", "nunit-extension-net10-pluggable-agent", "4.1.0-beta.1");
    public static ExtensionSpecifier Net11PluggableAgent = new ExtensionSpecifier(
        "NUnit.Extension.Net11PluggableAgent", "nunit-extension-net11-pluggable-agent", "4.0.0-beta.1");

    public static readonly ExtensionSpecifier[] BundledAgents = new ExtensionSpecifier[]
    {
        Net462PluggableAgent,
        Net80PluggableAgent,
        Net90PluggableAgent,
        Net10PluggableAgent,
        Net11PluggableAgent
    };

    public static IEnumerable<PackageReference> BundledNuGetAgents =>
        BundledAgents.Select(a => a.NuGetPackage);

    // Chocolatey public versions use the legacy prerelease spelling. Keep these
    // explicit so they refer to published packages rather than MyGet development builds.
    public static IEnumerable<PackageReference> BundledChocolateyAgents => new[]
    {
        new PackageReference(Net462PluggableAgent.ChocoId, "4.1.5-beta001"),
        new PackageReference(Net80PluggableAgent.ChocoId, "4.1.6-beta001"),
        new PackageReference(Net90PluggableAgent.ChocoId, "4.1.5-beta001"),
        new PackageReference(Net10PluggableAgent.ChocoId, "4.1.0-beta001"),
        new PackageReference(Net11PluggableAgent.ChocoId, "4.0.0-beta001")
    };
}

Task("InstallNuGetAgents")
    .Description("Installs just the NuGet agents we bundle with the GUI runner in the BIN  directory for testing.")
    .Does(() =>
    {
        foreach (var agent in KnownExtensions.BundledNuGetAgents)
            agent.Install(BuildSettings.ProjectDirectory + "bin");
    });

Task("InstallChocolateyAgents")
    .Description("Installs just the Chocolatey agents we bundle with the GUI runner in the BIN  directory for testing.")
    .Does(() =>
    {
        foreach (var agent in KnownExtensions.BundledChocolateyAgents)
            agent.Install(BuildSettings.ProjectDirectory + "bin");
    });

Task("InstallNUnitProjectLoader")
    .Description("Installs the NUnit Project Loader extension in the BIN directory for testing.")
    .Does(() =>
    {
        KnownExtensions.NUnitProjectLoader.NuGetPackage.Install(BuildSettings.ProjectDirectory + "bin");
    });

Task("InstallTeamCityEventListener")
    .Description("Installs the TeamCity Event Listener extension in the BIN directory for testing.")
    .Does(() =>
    {
        KnownExtensions.TeamCityEventListener.NuGetPackage.Install(BuildSettings.ProjectDirectory + "bin");
    });
