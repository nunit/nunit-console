// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System;
using System.Threading;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.Sockets;
using System.Runtime.Versioning;
using NUnit.Common;
using NUnit.Engine.Communication.Transports.Tcp;
using NUnit.Engine.Extensibility;
using NUnit.Extensibility;
using System.Runtime.InteropServices;
using System.Text;

namespace NUnit.Engine.Services
{
    /// <summary>
    /// The TestAgentService class coordinates the various agent providers by
    /// delegating agent acquisition and release to the appropriate provider,
    /// aggregating provider results and tracking which provider owns each agent.
    /// </summary>
    internal class TestAgentService : Service, ITestAgentService
    {
        private static readonly Logger log = InternalTrace.GetLogger(typeof(TestAgentService));

        private readonly List<ITestAgentProvider> _providers = new List<ITestAgentProvider>();

        // Index recording which provider owns each acquired agent.
        private readonly Dictionary<Guid, AgentOwnership> _agentOwners = new Dictionary<Guid, AgentOwnership>();

        public TestAgentService()
        {
        }

        #region ITestAgentService Implementation

        /// <summary>
        /// Gets a list containing <see cref="TestAgentInfo"/> for all available agents.
        /// </summary>
        public IList<TestAgentInfo> AvailableAgents
        {
            get
            {
                var agents = new List<TestAgentInfo>();

                foreach (var provider in _providers)
                    agents.AddRange(provider.AvailableAgents);

                return agents;
            }
        }

        /// <summary>
        /// Gets a list containing <see cref="TestAgentInfo"/> for any available agents,
        /// which are able to handle the specified package.
        /// </summary>
        /// <param name="package">A TestPackage</param>
        /// <returns>
        /// A list of suitable agents for running the package or an empty
        /// list if no agent is available for the package.
        /// </returns>
        public IList<TestAgentInfo> GetAgentsForPackage(TestPackage targetPackage)
        {
            if (targetPackage.Select(package => !package.HasSubPackages)
                .Any(package => RuntimeFrameworkService.GetRequestedFrameworkDiagnostic(package) is not null))
                return Array.Empty<TestAgentInfo>();

            var agents = new List<TestAgentInfo>();
            foreach (var agentSource in _providers)
                agents.AddRange(agentSource.GetAgentsForPackage(targetPackage));
            return agents;
        }

        /// <summary>
        /// Returns true if an agent can be found, which is suitable
        /// for running the provided test package. If the package requests
        /// an agent by name, only the provider of that agent is consulted.
        /// If it requests an agent type, only providers of that type are consulted.
        /// </summary>
        /// <param name="package">A TestPackage</param>
        public bool IsAgentAvailable(TestPackage package)
        {
            if (!TrySelectProviders(package, out var candidates, out _))
                return false;

            foreach (var agentSource in candidates)
                if (agentSource.IsAgentAvailable(package))
                    return true;
            return false;
        }

        /// <summary>
        /// Return an agent, which best matches the criteria defined
        /// in a TestPackage. If the package requests an agent by name,
        /// only the provider of that agent is consulted. If it requests
        /// an agent type, only providers of that type are consulted.
        /// </summary>
        /// <param name="package">The test package to be run</param>
        /// <returns>An ITestAgent</returns>
        /// <exception cref="InvalidOperationException">
        /// If no suitable agent is available, or the requested name and type are invalid or conflict.
        /// </exception>
        /// <remarks>Virtual to allow substitution of agents in testing.</remarks>
        public virtual ITestAgent GetAgent(TestPackage package)
        {
            // Target Runtime must be specified by this point
            string runtimeSetting = package.Settings.GetValueOrDefault(SettingDefinitions.TargetFrameworkName);
            Guard.OperationValid(runtimeSetting.Length > 0, "GetAgent called with no target runtime specified");

            if (!TrySelectProviders(package, out var candidates, out string? error))
                throw new InvalidOperationException(error);

            if (TryGetRequestedAgentName(package, out string? requestedAgent))
            {
                // No fallback to other providers: the user asked for this agent specifically.
                var provider = candidates[0];
                if (!provider.IsAgentAvailable(package))
                    throw new InvalidOperationException(AddDiagnostic(
                        $"Agent '{requestedAgent}' cannot run package {package.Name}.", package, candidates));

                return AcquireAgent(provider, package);
            }

            foreach (var agentSource in candidates)
                if (agentSource.IsAgentAvailable(package))
                    return AcquireAgent(agentSource, package);

            if (TryGetRequestedAgentType(package, out string? requestedType, out _))
                throw new InvalidOperationException(AddDiagnostic(
                    $"No available agent of type '{requestedType}' can run package {package.Name}.", package, candidates));

            throw new InvalidOperationException(AddDiagnostic(
                "No available agent matches the TestPackage", package, candidates));
        }

        // Explain restrictions of this platform and process only after all selected
        // providers have declined the request. A remote provider can still run the package.
        private static string AddDiagnostic(string message, TestPackage package, IEnumerable<ITestAgentProvider> candidates)
        {
            string runtimeSetting = package.Settings.GetValueOrDefault(SettingDefinitions.TargetFrameworkName);
            if (!Platform.IsWindows &&
                runtimeSetting.StartsWith(FrameworkIdentifiers.NetFramework + ",", StringComparison.OrdinalIgnoreCase) &&
                candidates.Any(provider => provider is LocalProcessAgentProvider))
                return message.TrimEnd('.') + ". Local .NET Framework test execution requires Windows.";

            // Don't explain the in-process agent to someone who didn't ask for it
            if (candidates.All(provider => provider is InProcessAgentProvider) &&
                InProcessAgentProvider.GetRefusalReason(package) is string reason)
                return message.TrimEnd('.') + ". " + reason;

            return message;
        }

        private ITestAgent AcquireAgent(ITestAgentProvider provider, TestPackage package)
        {
            var agent = provider.GetAgent(package);
            lock (_agentOwners)
                _agentOwners.Add(agent.Id, new AgentOwnership(agent, provider));

            if (TryGetSelectedAgentType(provider, package, out TestAgentType selectedType))
                package.ApplySetting(SettingDefinitions.SelectedAgentType.WithValue(selectedType.ToString()), false);

            log.Debug($"Returning agent {agent.Id:B}");
            return agent;
        }

        /// <summary>
        /// Works out which providers may be consulted for a package, based on the agent
        /// name and type it requests. Returns false, with an error message the runner can
        /// show, if the request is invalid or can't be satisfied by any provider.
        /// </summary>
        private bool TrySelectProviders(TestPackage package, out IList<ITestAgentProvider> candidates, [NotNullWhen(false)] out string? error)
        {
            candidates = Array.Empty<ITestAgentProvider>();
            error = RuntimeFrameworkService.GetRequestedFrameworkDiagnostic(package);
            if (error is not null)
                return false;

            bool typeRequested = TryGetRequestedAgentType(package, out string? typeName, out TestAgentType requestedType);
            if (typeName is not null && !typeRequested)
            {
                error = $"Unknown agent type '{typeName}'. Valid types are {nameof(TestAgentType.InProcess)}, {nameof(TestAgentType.LocalProcess)} and {nameof(TestAgentType.RemoteProcess)}. " +
                    $"Leave {SettingDefinitions.RequestedAgentType.Name} empty to accept the default.";
                return false;
            }

            if (TryGetRequestedAgentName(package, out string? requestedAgent))
            {
                var provider = FindProviderForAgent(requestedAgent);
                if (provider is null)
                {
                    error = $"No agent named '{requestedAgent}' is available.";
                    return false;
                }

                if (typeRequested && !provider.AvailableAgents.Any(info => info.AgentName == requestedAgent && info.AgentType == requestedType))
                {
                    error = $"Agent '{requestedAgent}' is not of the requested agent type '{typeName}'.";
                    return false;
                }

                candidates = new[] { provider };
                return true;
            }

            if (typeRequested)
            {
                candidates = _providers.Where(p => p.AvailableAgents.Any(info => info.AgentType == requestedType)).ToList();
                if (candidates.Count == 0)
                {
                    error = $"No agent of type '{typeName}' is available.";
                    return false;
                }

                return true;
            }

            candidates = _providers;
            return true;
        }

        private static bool TryGetRequestedAgentName(TestPackage package, [NotNullWhen(true)] out string? agentName)
        {
            agentName = package.Settings.GetValueOrDefault(SettingDefinitions.RequestedAgentName);
            return !string.IsNullOrEmpty(agentName);
        }

        /// <summary>
        /// Gets the requested agent type, if any. Returns false if no type is requested, or if the
        /// requested name isn't one of the <see cref="TestAgentType"/> names that can be requested;
        /// the name is then non-null.
        /// </summary>
        private static bool TryGetRequestedAgentType(TestPackage package, out string? typeName, out TestAgentType agentType)
        {
            agentType = default;
            typeName = package.Settings.GetValueOrDefault(SettingDefinitions.RequestedAgentType);
            if (string.IsNullOrEmpty(typeName))
            {
                typeName = null;
                return false;
            }

            // Only the three agent types may be requested. Enum.TryParse would also accept numbers
            // and comma-separated names, and Any is the enum's zero value, not a type of agent:
            // an empty setting already means the default.
            switch (typeName)
            {
                case nameof(TestAgentType.InProcess):
                    agentType = TestAgentType.InProcess;
                    return true;
                case nameof(TestAgentType.LocalProcess):
                    agentType = TestAgentType.LocalProcess;
                    return true;
                case nameof(TestAgentType.RemoteProcess):
                    agentType = TestAgentType.RemoteProcess;
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>
        /// Gets the type of the agent a provider has just selected, from the name the provider
        /// recorded. If that name isn't one the provider publishes, or no name was recorded,
        /// the type is still known when all the provider's agents are of one type.
        /// </summary>
        private static bool TryGetSelectedAgentType(ITestAgentProvider provider, TestPackage package, out TestAgentType agentType)
        {
            string selectedName = package.Settings.GetValueOrDefault(SettingDefinitions.SelectedAgentName);
            var agents = provider.AvailableAgents;
            var named = agents.Where(info => info.AgentName == selectedName).ToList();
            var types = (named.Count > 0 ? named : agents)
                .Select(info => info.AgentType)
                .Distinct()
                .ToList();

            agentType = types.Count == 1 ? types[0] : default;
            return types.Count == 1;
        }

        /// <summary>
        /// Returns the provider that publishes an agent with the given name, using an
        /// exact match. If more than one provider publishes the name, the first wins.
        /// </summary>
        private ITestAgentProvider? FindProviderForAgent(string agentName)
        {
            ITestAgentProvider? found = null;

            foreach (var provider in _providers)
            {
                if (!provider.AvailableAgents.Any(info => info.AgentName == agentName))
                    continue;

                if (found is null)
                    found = provider;
                else
                    log.Warning($"Agent name '{agentName}' is published by more than one provider. Using {found.GetType().Name}.");
            }

            return found;
        }

        /// <summary>
        /// Releases the test agent back to the provider. Only the provider knows what to do
        /// with the agent, which may include terminating it or keeping it alive for future use.
        /// </summary>
        /// <param name="agent">An agent previously provided by a call to GetAgent.</param>
        /// <exception cref="InvalidOperationException">
        /// If the agent was never acquired, was already released, or another return is in progress.
        /// </exception>
        /// <remarks>
        /// Ownership is removed only after the provider confirms release. A failed
        /// release may be retried through the same agency. An overlapping return is
        /// rejected without holding bookkeeping locks during provider I/O or callbacks.
        /// Virtual to allow substitution of agents and providers in runner tests.
        /// </remarks>
        public virtual void ReturnAgent(ITestAgent agent)
        {
            AgentOwnership ownership;
            lock (_agentOwners)
            {
                if (!_agentOwners.TryGetValue(agent.Id, out ownership!) || !ReferenceEquals(ownership.Agent, agent)
                    || ownership.Returning)
                    throw new InvalidOperationException("The agent is not owned or a return is already in progress.");
                ownership.Returning = true;
            }

            try
            {
                ownership.Provider.ReturnAgent(agent);
                lock (_agentOwners)
                    _agentOwners.Remove(agent.Id);
            }
            finally
            {
                lock (_agentOwners)
                    ownership.Returning = false;
            }
        }

        /// <summary>
        /// Returns true if the specified agent is currently active,
        /// i.e. owned by one of the providers.
        /// </summary>
        /// <param name="agentId">The ID of the agent to check.</param>
        /// <returns>True if the agent is active; otherwise, false.</returns>
        public bool IsAgentActive(Guid agentId)
        {
            lock (_agentOwners)
                return _agentOwners.ContainsKey(agentId);
        }

        /// <summary>
        /// Determines whether this exact acquired agent belongs to the in-process
        /// provider. Runner lifetime decisions use ownership, rather than a package
        /// setting which may have been supplied by the caller or an earlier run.
        /// </summary>
        internal bool IsInProcessAgent(ITestAgent agent)
        {
            lock (_agentOwners)
                return _agentOwners.TryGetValue(agent.Id, out var ownership) &&
                    ReferenceEquals(ownership.Agent, agent) && !ownership.Returning &&
                    ownership.Provider is InProcessAgentProvider;
        }

        #endregion

        #region Service Overrides

        public override void StopService()
        {
            base.StopService();
        }

        public override void StartService()
        {
            base.StartService();

            try
            {
                // Enumerate all ITestagentProvider services, excluding this instance.
                _providers.Clear();
                foreach (var provider in ServiceContext.GetServices<ITestAgentProvider>())
                {
                    provider.AgentExited += OnAgentExit;
                    _providers.Add(provider);
                }
            }
            catch
            {
                Status = ServiceStatus.Error;
                throw;
            }
        }

        private void OnAgentExit(object sender, AgentExitedEventArgs e)
        {
            var sb = new StringBuilder($"Agent {e.Agent.Id:B} exited unexpectedly.");
            if (e.ExitCode is not null)
                sb.Append($" Native process exit code: {e.ExitCode}.");
            if (!string.IsNullOrEmpty(e.Message))
                sb.AppendLine($"{e.Message}");
            string message = sb.ToString();

            lock (_agentOwners)
            {
                if (!_agentOwners.TryGetValue(e.Agent.Id, out var ownership)
                    || !ReferenceEquals(ownership.Provider, sender)
                    || !ReferenceEquals(ownership.Agent, e.Agent))
                    return;

                // This may run on a process-exit callback thread. Retain the
                // diagnostic for the runner and ownership until return succeeds.
                ownership.ExitMessage = message;
            }

            log.Error(message);
        }

        #endregion

        /// <summary>
        /// Retains the exact acquired reference and its originating provider until release succeeds.
        /// A remote reference is active ownership, not proof that its server remains reachable.
        /// </summary>
        private sealed class AgentOwnership
        {
            internal AgentOwnership(ITestAgent agent, ITestAgentProvider provider)
            {
                Agent = agent;
                Provider = provider;
            }

            internal ITestAgent Agent { get; }
            internal ITestAgentProvider Provider { get; }
            internal bool Returning { get; set; }
            internal string? ExitMessage { get; set; }
        }

        /// <summary>
        /// Terminate an acquired agent by killing its process, if its provider
        /// supports that. Currently only local process agents can be terminated.
        /// </summary>
        /// <returns>True if the agent was terminated, otherwise false.</returns>
        internal virtual bool TerminateAgent(ITestAgent agent)
        {
            LocalProcessAgentProvider? localProvider;
            lock (_agentOwners)
            {
                if (!_agentOwners.TryGetValue(agent.Id, out var ownership)
                    || !ReferenceEquals(ownership.Agent, agent)
                    || ownership.Returning)
                    return false;

                localProvider = ownership.Provider as LocalProcessAgentProvider;
            }

            // Don't hold the ownership index lock while waiting for the process to exit.
            return localProvider?.TerminateAgent(agent.Id) ?? false;
        }

        internal string? GetAgentExitMessage(Guid agentId)
        {
            AgentOwnership ownership;
            lock (_agentOwners)
            {
                if (!_agentOwners.TryGetValue(agentId, out ownership!))
                    return null;

                if (ownership.ExitMessage is not null)
                    return ownership.ExitMessage;
            }

            // The local diagnostic can wait for native exit; do not hold the
            // ownership index lock while calling the provider.
            return ownership.Provider is LocalProcessAgentProvider localProvider
                ? localProvider.GetAgentExitMessage(agentId)
                : null;
        }
    }
}
