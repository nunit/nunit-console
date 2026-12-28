// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System;
using System.Linq;
using NUnit.Common;
using NUnit.Extensibility;
using NUnit.Framework;

namespace NUnit.Engine.Services
{
    /// <summary>
    /// Checks launcher metadata against the runtime selected for execution, including
    /// a missing assembly runtime that was promoted to the coordinator's newer runtime.
    /// </summary>
    public class LocalProcessAgentSelectionTests
    {
        [TestCase(true)]
        [TestCase(false)]
        public void DisabledLauncherIsNotSuitable(bool hasRuntimeMetadata)
        {
            var package = new TestPackage("test-assembly.dll").SubPackages[0];
            package.AddSetting(SettingDefinitions.TargetFrameworkName.WithValue(".NETCoreApp,Version=v10.0"), false);
            using var assembly = new ExtensionAssembly(typeof(LocalProcessAgentSelectionTests).Assembly.Location, false);
            var type = assembly.Assembly.MainModule.Types.Single(value => value.FullName == typeof(LocalProcessAgentSelectionTests).FullName);
            var node = new ExtensionNode(assembly, type) { Enabled = false };
            if (hasRuntimeMetadata)
                node.AddProperty("TargetFramework", ".NETCoreApp,Version=v10.0");

            Assert.That(LocalProcessAgentProvider.CanCreateAgent(node, package), Is.False);
            Assert.That(node.Status, Is.EqualTo(ExtensionStatus.Unloaded));
        }

        [Test]
        public void SelectionHonorsChangesToEnabledState()
        {
            using var engine = new TestEngine { InternalTraceLevel = InternalTraceLevel.Off };
            engine.Initialize();
            var extensions = engine.Services.GetService<ExtensionService>();
            var provider = engine.Services.GetService<LocalProcessAgentProvider>();
            using var assembly = new ExtensionAssembly(typeof(DisabledLauncherProbe).Assembly.Location, false);
            extensions._extensionManager.FindExtensionsInAssembly(assembly);

            string name = typeof(DisabledLauncherProbe).FullName!;
            var node = extensions.GetExtensionNodes("/NUnit/Engine/AgentLaunchers").Single(candidate => candidate.TypeName == name);
            var package = new TestPackage("dummy.dll").SubPackages[0];
            package.AddSetting(SettingDefinitions.TargetFrameworkName.WithValue(DisabledLauncherProbe.RUNTIME), false);

            // Populate the provider's agent information while the preferred launcher is enabled.
            extensions.EnableExtension(name, true);
            Assert.That(provider.AvailableAgents.Select(agent => agent.AgentName), Does.Contain(name));

            extensions.EnableExtension(name, false);
            Assert.That(node.Enabled, Is.False);
            Assert.That(provider.AvailableAgents.Select(agent => agent.AgentName), Does.Not.Contain(name));
            Assert.That(provider.GetAgentsForPackage(package).Select(agent => agent.AgentName), Does.Not.Contain(name));
            Assert.That(node.Status, Is.EqualTo(ExtensionStatus.Unloaded));

            // Explicit selection of the disabled launcher cannot fall back to a different one.
            package.AddSetting(SettingDefinitions.RequestedAgentName.WithValue(name), false);
            Assert.That(provider.IsAgentAvailable(package), Is.False);
            Assert.That(() =>
            {
                using var process = provider.CreateAgentProcess(Guid.NewGuid(), provider.TcpEndPoint, package);
            }, Throws.TypeOf<NUnitEngineException>());
            package.RemoveSetting(SettingDefinitions.RequestedAgentName, false);

            // A compatible enabled launcher can still supply the process.
            Assert.That(provider.IsAgentAvailable(package), Is.True);
            using (var process = provider.CreateAgentProcess(Guid.NewGuid(), provider.TcpEndPoint, package))
                Assert.That(package.Settings.GetValueOrDefault(SettingDefinitions.SelectedAgentName),
                    Is.EqualTo(nameof(EnabledLauncherProbe)));

            extensions.EnableExtension(name, true);
            Assert.That(provider.AvailableAgents.Select(agent => agent.AgentName), Does.Contain(name));
            using (var process = provider.CreateAgentProcess(Guid.NewGuid(), provider.TcpEndPoint, package))
                Assert.That(package.Settings.GetValueOrDefault(SettingDefinitions.SelectedAgentName),
                    Is.EqualTo(nameof(DisabledLauncherProbe)));
        }

        [TestCase(6, 10, 8, false)]
        [TestCase(7, 10, 8, false)]
        [TestCase(7, 10, 9, false)]
        [TestCase(7, 10, 10, true)]
        [TestCase(8, 10, 8, false)]
        [TestCase(8, 8, 8, true)]
        [TestCase(7, 8, 8, true)]
        [TestCase(7, 0, 8, true)]
        [TestCase(10, 0, 8, false)]
        public void UsesResolvedRuntimeWhenPresent(int imageVersion, int resolvedVersion, int agentVersion, bool expected)
        {
            var package = new TestPackage("test-assembly.dll").SubPackages[0];
            package.AddSetting(SettingDefinitions.ImageTargetFrameworkName.WithValue($".NETCoreApp,Version=v{imageVersion}.0"), false);
            if (resolvedVersion != 0)
                package.AddSetting(SettingDefinitions.TargetFrameworkName.WithValue($".NETCoreApp,Version=v{resolvedVersion}.0"), false);

            using var assembly = new ExtensionAssembly(typeof(LocalProcessAgentSelectionTests).Assembly.Location, false);
            var type = assembly.Assembly.MainModule.Types.Single(value => value.FullName == typeof(LocalProcessAgentSelectionTests).FullName);
            var node = new ExtensionNode(assembly, type);
            node.AddProperty("TargetFramework", $".NETCoreApp,Version=v{agentVersion}.0");

            Assert.That(LocalProcessAgentProvider.CanCreateAgent(node, package), Is.EqualTo(expected));
        }

        [TestCase(".NETFramework,Version=v4.6.2", ".NETCoreApp,Version=v10.0", false)]
        [TestCase(".NETCoreApp,Version=v8.0", ".NETFramework,Version=v4.6.2", false)]
        [TestCase(".NETCoreApp,Version=v11.0", ".NETCoreApp,Version=v10.0", false)]
        [TestCase(".NETCoreApp,Version=v5.0", ".NETCoreApp,Version=v8.0", true)]
        [TestCase(".NETFramework,Version=v2.0", ".NETFramework,Version=v4.6.2", true)]
        [TestCase(".NETFramework,Version=v3.5", ".NETFramework,Version=v4.6.2", true)]
        public void RequestedRuntimeMustAlsoSupportImage(string image, string requested, bool expected)
        {
            var package = new TestPackage("test-assembly.dll").SubPackages[0];
            package.AddSetting(SettingDefinitions.ImageTargetFrameworkName.WithValue(image), false);
            package.AddSetting(SettingDefinitions.RequestedFrameworkName.WithValue(requested), false);
            package.AddSetting(SettingDefinitions.TargetFrameworkName.WithValue(requested), false);

            using var assembly = new ExtensionAssembly(typeof(LocalProcessAgentSelectionTests).Assembly.Location, false);
            var type = assembly.Assembly.MainModule.Types.Single(value => value.FullName == typeof(LocalProcessAgentSelectionTests).FullName);
            var node = new ExtensionNode(assembly, type);
            node.AddProperty("TargetFramework", requested);

            bool platformSupportsAgent = Platform.IsWindows || !requested.StartsWith(FrameworkIdentifiers.NetFramework + ",", StringComparison.Ordinal);
            Assert.That(LocalProcessAgentProvider.CanCreateAgent(node, package), Is.EqualTo(expected && platformSupportsAgent));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void FrameworkLauncherRequiresWindows(bool runtimeResolved)
        {
            var package = new TestPackage("test-assembly.dll").SubPackages[0];
            package.AddSetting(SettingDefinitions.ImageTargetFrameworkName.WithValue(".NETFramework,Version=v4.6.2"), false);
            if (runtimeResolved)
                package.AddSetting(SettingDefinitions.TargetFrameworkName.WithValue(".NETFramework,Version=v4.6.2"), false);

            using var assembly = new ExtensionAssembly(typeof(LocalProcessAgentSelectionTests).Assembly.Location, false);
            var type = assembly.Assembly.MainModule.Types.Single(value => value.FullName == typeof(LocalProcessAgentSelectionTests).FullName);
            var node = new ExtensionNode(assembly, type);
            node.AddProperty("TargetFramework", ".NETFramework,Version=v4.6.2");

            Assert.That(LocalProcessAgentProvider.CanCreateAgent(node, package), Is.EqualTo(Platform.IsWindows));
        }
    }
}
