// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System;
using System.Collections.Generic;
using System.Runtime.Versioning;

using NUnit.Common;
using NUnit.Engine.Agents;
using NUnit.Engine.Extensibility;

namespace NUnit.Engine.Services
{
    /// <summary>
    /// InProcessAgentProvider provides an agent from the engine's own copy of
    /// NUnit.Agent.Core, which runs tests in the current process. The tests run
    /// on the runtime the process is using, whatever they target.
    /// </summary>
    internal class InProcessAgentProvider : Service, ITestAgentProvider
    {
#if NETFRAMEWORK
        private static readonly FrameworkName AGENT_RUNTIME = new FrameworkName(FrameworkIdentifiers.NetFramework, new Version(4, 6, 2));
        private const string RUNTIME_DISPLAY_NAME = ".NET Framework";
#else
        // May be later than the runtime we were built for, if the runner rolled forward.
        private static readonly FrameworkName AGENT_RUNTIME =
            new FrameworkName(FrameworkIdentifiers.NetCoreApp, new Version(Environment.Version.Major, Environment.Version.Minor));
        private static readonly string RUNTIME_DISPLAY_NAME = $".NET {AGENT_RUNTIME.Version}";
#endif

        private static readonly Logger log = InternalTrace.GetLogger(typeof(InProcessAgentProvider));

        // Runners request this agent by name via the RequestedAgentName setting.
        // The console's --inprocess option depends on it, so don't change it lightly.
        private const string AGENT_NAME = "InProcessAgent";

        private static readonly IList<TestAgentInfo> NO_AGENTS = new List<TestAgentInfo>().AsReadOnly();

        private static readonly IList<TestAgentInfo> AVAILABLE_AGENTS =
            new List<TestAgentInfo> { new TestAgentInfo(AGENT_NAME, TestAgentType.InProcess, AGENT_RUNTIME) }.AsReadOnly();

        #region ITestAgentProvider Implementation

        /// <summary>
        /// Gets a read-only list containing the <see cref="TestAgentInfo"/> of the in-process agent.
        /// </summary>
        public IList<TestAgentInfo> AvailableAgents => AVAILABLE_AGENTS;

        public IList<TestAgentInfo> GetAgentsForPackage(TestPackage package)
        {
            return IsAgentAvailable(package) ? AVAILABLE_AGENTS : NO_AGENTS;
        }

        // Required by the interface, but in-process agents never exit independently.
        public event AgentExitedEventHandler? AgentExited
        {
            add { }
            remove { }
        }

        public bool IsAgentAvailable(TestPackage package)
        {
            // Running in-process changes the process boundary, so it must be requested
            // explicitly, by name or by type. Neither may ask for something else.
            string requestedAgent = package.Settings.GetValueOrDefault(SettingDefinitions.RequestedAgentName);
            string requestedType = package.Settings.GetValueOrDefault(SettingDefinitions.RequestedAgentType);
            bool nameMatches = requestedAgent == AGENT_NAME;
            bool typeMatches = requestedType == nameof(TestAgentType.InProcess);

            if (!nameMatches && !typeMatches)
                return false;
            if (requestedAgent.Length > 0 && !nameMatches)
                return false;
            if (requestedType.Length > 0 && !typeMatches)
                return false;

            return package.Settings.HasSetting(SettingDefinitions.ImageTargetFrameworkName)
                && GetRefusalReason(package) is null;
        }

        public ITestAgent GetAgent(TestPackage package)
        {
            if (!IsAgentAvailable(package))
                throw new InvalidOperationException(
                    $"No agents are available for package {package.Name}. GetAgent should not be called when IsAgentAvailable returns false.");

            // Each package (one per assembly) gets its own agent, so each needs its own id.
            var agent = new InProcessTestAgent(Guid.NewGuid());

            log.Info($"Selected agent {AGENT_NAME} ({agent.Id})");
            package.ApplySetting(SettingDefinitions.SelectedAgentName.WithValue(AGENT_NAME), false);
            return agent;
        }

        public void ReturnAgent(ITestAgent agent)
        {
            // TODO: Close any open tests, dispose resources, keep the agent available for reuse.
        }

        #endregion

        #region Helper Methods

        /// <summary>
        /// Explains why an assembly can't run in the current process. Returns null
        /// if it can, or if its target framework isn't known.
        /// </summary>
        internal static string? GetRefusalReason(TestPackage package)
        {
            string targetName = package.Settings.GetValueOrDefault(SettingDefinitions.ImageTargetFrameworkName);
            if (targetName.Length == 0)
                return null;

            var target = new FrameworkName(targetName);
            bool canLoad = target.Identifier == AGENT_RUNTIME.Identifier;
#if !NETFRAMEWORK
            // .NET Framework 4.x updates in place: the installed runtime (typically 4.8.1)
            // can load any 4.x target, so the version is only compared for .NET.
            canLoad &= target.Version <= AGENT_RUNTIME.Version;
#endif
            if (!canLoad)
                return $"It targets {targetName}, which can't run in the current {RUNTIME_DISPLAY_NAME} process.";

            bool requiresX86 = package.Settings.GetValueOrDefault(SettingDefinitions.ImageRequiresX86)
                || package.Settings.GetValueOrDefault(SettingDefinitions.RunAsX86);
            if (requiresX86 && Environment.Is64BitProcess)
                return "It requires X86, which can't run in the current 64-bit process.";

            return null;
        }

        #endregion
    }
}
