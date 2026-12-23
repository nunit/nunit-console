// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.Versioning;

using NUnit.Common;
using NUnit.Engine.Extensibility;
using NUnit.Extensibility;

namespace NUnit.Engine.Services
{
    /// <summary>
    /// InProcessAgentProvider provides a single in-process agent targeting
    /// either net462 or net10.0. These two target versions match the two targets
    /// used by the NUnit engine and console runner. More flexible targeting is
    /// a desirable feature, which may be introduced at a later time.
    /// </summary>
    internal class InProcessAgentProvider : Service, ITestAgentProvider
    {
#if NETFRAMEWORK
        private static readonly FrameworkName AGENT_RUNTIME = new FrameworkName(".NETFramework", new Version(4, 6, 2));
#else
        private static readonly FrameworkName AGENT_RUNTIME = new FrameworkName(".NETCoreApp", new Version(10, 0));
#endif

        private static readonly Logger log = InternalTrace.GetLogger(typeof(InProcessAgentProvider));

        private const string INPROCESS_AGENTS_PATH = "/NUnit/Engine/InProcessAgents";

        // Runners request this agent by name via the RequestedAgentName setting.
        // The console's --inprocess option depends on it, so don't change it lightly.
        private const string AGENT_NAME = "InProcessAgent";

        private static readonly IList<TestAgentInfo> NO_AGENTS = new List<TestAgentInfo>().AsReadOnly();

        private readonly TestAgentInfo _agentInfo;
        private readonly IList<TestAgentInfo> _availableAgents;

        private ExtensionService? _extensionService;

        public InProcessAgentProvider()
        {
            _agentInfo = new TestAgentInfo(AGENT_NAME, TestAgentType.InProcess, AGENT_RUNTIME);
            _availableAgents = new List<TestAgentInfo> { _agentInfo }.AsReadOnly();
        }

        #region ITestAgentProvider Implementation

        /// <summary>
        /// Gets a read-only list containing <see cref="TestAgentInfo"/> when a compatible
        /// in-process agent extension is installed and enabled.
        /// </summary>
        public IList<TestAgentInfo> AvailableAgents => FindAgentNode() is not null ? _availableAgents : NO_AGENTS;

        public IList<TestAgentInfo> GetAgentsForPackage(TestPackage package)
        {
            return IsAgentAvailable(package) ? _availableAgents : NO_AGENTS;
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

            if (package.Settings.GetSetting(SettingDefinitions.ImageTargetFrameworkName.Name) is not string name)
                return false;

            var targetFramework = new FrameworkName(name);
            if (!targetFramework.Identifier.Equals(AGENT_RUNTIME.Identifier))
                return false;

#if NETFRAMEWORK
            // .NET Framework 4.x updates in place: the installed runtime (typically 4.8.1)
            // can load any 4.x target, regardless of the version we were built for.
            return FindAgentNode() is not null;
#else
            return targetFramework.Version <= AGENT_RUNTIME.Version && FindAgentNode() is not null;
#endif
        }

        public ITestAgent GetAgent(TestPackage package)
        {
            if (!IsAgentAvailable(package))
                throw new InvalidOperationException(
                    $"No agents are available for package {package.Name}. GetAgent should not be called when IsAgentAvailable returns false.");

            Guard.OperationValid(_extensionService is not null, "ExtensionService is not available.");
            // Several pluggable agents may provide in-process agents; use the one built for our runtime.
            var node = FindAgentNode()
                ?? throw new InvalidOperationException($"No in-process agent extension for {AGENT_RUNTIME} is installed at {INPROCESS_AGENTS_PATH}.");

            object extension;
            try
            {
                // In-process agents take their agent id as a constructor argument. Each package
                // (one per assembly) gets its own agent, so each needs its own id.
                extension = node.CreateExtensionObject(Guid.NewGuid());
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException(
                    $"Extension {node.TypeName} at {INPROCESS_AGENTS_PATH} could not be created.", ex);
            }

            var agent = extension as ITestAgent ?? throw new InvalidOperationException(
                $"Extension {node.TypeName} at {INPROCESS_AGENTS_PATH} does not implement ITestAgent.");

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

        private ExtensionNode? FindAgentNode() => _extensionService is null
            ? null
            : SelectAgentNode(_extensionService.GetExtensionNodes(INPROCESS_AGENTS_PATH), AGENT_RUNTIME);

        /// <summary>
        /// Selects an enabled in-process agent node whose TargetFramework property matches
        /// the given runtime, or null if none does.
        /// </summary>
        internal static T? SelectAgentNode<T>(IEnumerable<T> nodes, FrameworkName runtime)
            where T : class, IExtensionNode
        {
            foreach (var node in nodes)
            {
                if (!node.Enabled)
                    continue;

                foreach (var value in node.GetValues("TargetFramework"))
                {
                    if (TryParseFrameworkName(value, out var framework) && framework.Equals(runtime))
                        return node;
                }
            }

            return null;
        }

        private static bool TryParseFrameworkName(string value, [NotNullWhen(true)] out FrameworkName? framework)
        {
            try
            {
                framework = new FrameworkName(value);
                return true;
            }
            catch (ArgumentException)
            {
                framework = null;
                return false;
            }
        }

        #endregion

        #region Service Overrides

        public override void StartService()
        {
            // The base call verifies that a ServiceContext exists and marks the service as started.
            base.StartService();

            try
            {
                // GetService throws if ExtensionService is not registered.
                _extensionService = ServiceContext.GetService<ExtensionService>();
            }
            catch (Exception ex)
            {
                Status = ServiceStatus.Error;
                log.Error($"Failed to start InProcessAgentProvider: {ex}");
                throw;
            }
        }

        #endregion
    }
}
