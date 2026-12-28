// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using NUnit.Common;
using NUnit.Engine.Communication.Transports.Tcp;
using NUnit.Engine.Extensibility;
using NUnit.Extensibility;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace NUnit.Engine.Services
{
    internal class LocalProcessAgentProvider : Service, ITestAgentProvider, ITestAgency
    {
        private static readonly Logger log = InternalTrace.GetLogger(typeof(LocalProcessAgentProvider));

        private const string AGENT_LAUNCHERS_PATH = "/NUnit/Engine/AgentLaunchers";

        private const int NORMAL_TIMEOUT = 30000;               // 30 seconds
        private const int DEBUG_TIMEOUT = NORMAL_TIMEOUT * 10;  // 5 minutes

        private ExtensionService? _extensionService;
        private AgentStore _agentStore = new AgentStore();

        // Index used to retrieve the agentId of a terminated process
        internal readonly ConcurrentDictionary<Process, Guid> _agentProcessIndex = new ConcurrentDictionary<Process, Guid>();

        // Agents killed by TerminateAgent, whose exit is expected and not reported
        private readonly ConcurrentDictionary<Guid, bool> _terminatedAgents = new ConcurrentDictionary<Guid, bool>();

        private const int WAIT_FOR_TERMINATION = 5000;

        private TestAgencyTcpTransport _tcpTransport; // .NET Standard 2.0

        internal virtual string TcpEndPoint => _tcpTransport.ServerUrl;

        // Limit in elapsed time, for an agent that uses no processor time because it's
        // unable to connect. Virtual to allow tests to use a shorter time.
        internal virtual int AgentConnectionTimeout => 120000; // 2 minutes

        /// <summary>
        /// Starts the configured process. Virtual so connection tests can
        /// arrange a registration while the launch call is still in progress.
        /// </summary>
        internal virtual void StartAgentProcess(Process process)
        {
            if (!process.Start())
                throw new NUnitEngineException("Unable to start the agent process.");
        }

        public LocalProcessAgentProvider()
            : this("TestAgency", 0)
        {
        }

        public LocalProcessAgentProvider(string uri, int port)
        {
            _tcpTransport = new TestAgencyTcpTransport(this, port);
        }

        #region ITestAgentInfo Implementation

        /// <summary>
        /// Gets a list containing <see cref="TestAgentInfo"/> for the currently enabled launchers.
        /// </summary>
        public IList<TestAgentInfo> AvailableAgents
        {
            get
            {
                var availableAgents = new List<TestAgentInfo>();

                foreach (var node in LauncherNodes)
                {
                    string agentName = node.TypeName;
                    TestAgentType agentType = TestAgentType.LocalProcess;
                    string? targetFramework = node.GetValues("TargetFramework").FirstOrDefault();
                    // We try to avoid instantiating the agent to determine its target runtime,
                    // which may be specified as a property of the extension node.
                    var targetFrameworkName = targetFramework is not null
                        ? new FrameworkName(targetFramework)
                        : GetLauncherInstance(node).AgentInfo.TargetRuntime;
                    // ??? Check agentType?
                    availableAgents.Add(new TestAgentInfo(agentName, agentType, targetFrameworkName));
                }

                return availableAgents;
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
        public IList<TestAgentInfo> GetAgentsForPackage(TestPackage package)
        {
            Guard.ArgumentNotNull(package, nameof(package));

            // This method is primarily intended for use in implementing a command-line
            // option to allow selection of the agent to be used for a test run. Because
            // the option would apply to all assemblies being run, any agents returned
            // must be able to run all assemblies.

            // Initialize lists with ALL available agents
            var availableAgents = AvailableAgents;
            var validAgentNames = new HashSet<string>(availableAgents.Select(info => info.AgentName));
            var launcherNodes = LauncherNodes;

            // Look at each included assembly package to see if any names should be removed
            foreach (var assemblyPackage in package.Select(p => p.IsAssemblyPackage))
            {
                // Collect names of agents that work for each assembly
                var agentsForAssembly = new HashSet<string>();
                foreach (var node in launcherNodes)
                {
                    if (CanCreateAgent(node, assemblyPackage))
                        agentsForAssembly.Add(node.TypeName);
                }

                // Remove agents from final result if they don't work for this assembly
                validAgentNames.IntersectWith(agentsForAssembly);
            }

            // Finish up by excluding all unsuitable entries from the List of available agents.
            return availableAgents.Where(info => validAgentNames.Contains(info.AgentName)).ToList();
        }

        #endregion

        #region ITestAgentProvider Implementation

        public event AgentExitedEventHandler? AgentExited;

        /// <summary>
        /// Returns true if an agent can be found, which is suitable
        /// for running the provided test package.
        /// </summary>
        /// <param name="package">A TestPackage</param>
        public bool IsAgentAvailable(TestPackage package)
        {
            // If a specific agent was requested, only that launcher counts, so that
            // a request for an agent from another provider is not claimed here.
            string requestedAgent = package.Settings.GetValueOrDefault(SettingDefinitions.RequestedAgentName);
            bool specificAgentRequested = !string.IsNullOrEmpty(requestedAgent);

            foreach (var node in LauncherNodes)
            {
                if (specificAgentRequested && node.TypeName != requestedAgent)
                    continue;

                if (CanCreateAgent(node, package))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// Return an agent, which best matches the criteria defined
        /// in a TestPackage.
        /// </summary>
        /// <param name="package">The test package to be run</param>
        /// <returns>An ITestAgent</returns>
        /// <exception cref="ArgumentException">If no agent is available.</exception>
        /// <remarks>Virtual to allow substitution of agents in testing.</remarks>
        public ITestAgent GetAgent(TestPackage package)
        {
            // Target Runtime must be specified by this point.
            string runtimeSetting = package.Settings.GetValueOrDefault(SettingDefinitions.TargetFrameworkName);
            Guard.OperationValid(runtimeSetting.Length > 0, "LaunchAgentProcess called with no target runtime specified");

            var targetRuntime = new FrameworkName(runtimeSetting);
            var agentId = Guid.NewGuid();
            var agentProcess = CreateAgentProcess(agentId, TcpEndPoint, package); // ??? Is TcpEndPoint correct?

            EventHandler onExited = (sender, e) => OnAgentExit(agentProcess);
            agentProcess.Exited += onExited;

            // Both registration and the exit callback can arrive before
            // Process.Start returns. Make the process known to both first.
            _agentStore.AddAgent(agentId, agentProcess);
            _agentProcessIndex.TryAdd(agentProcess, agentId);
            try
            {
                StartAgentProcess(agentProcess);
            }
            catch
            {
                agentProcess.Exited -= onExited;
                _agentProcessIndex.TryRemove(agentProcess, out _);
                _agentStore.RemoveAgent(agentId);
                agentProcess.Dispose();
                throw;
            }
            log.Debug("Launched Agent process {0} - see nunit-agent_{0}.log", agentProcess.Id);
            log.Debug("Command line: \"{0}\" {1}", agentProcess.StartInfo.FileName, agentProcess.StartInfo.Arguments);

            // An agent may have exited before the launch call finished.
            if (agentProcess.HasExited)
                OnAgentExit(agentProcess);

            log.Debug($"Waiting for agent {agentId:B} to register");

            const int pollTime = 200;

            // Increase the timeout to give time to attach a debugger
            bool debug = package.Settings.GetValueOrDefault(SettingDefinitions.DebugAgent) ||
                         package.Settings.GetValueOrDefault(SettingDefinitions.PauseBeforeRun);

            int waitTime = debug ? DEBUG_TIMEOUT : NORMAL_TIMEOUT;

            // Wait for agent registration based on the agent actually getting processor time to avoid falling over
            // under process starvation. An idle agent gets almost none, so there's also a limit on elapsed time,
            // except when debugging, where the user decides how long it takes.
            var elapsed = Stopwatch.StartNew();
            while (!agentProcess.HasExited
                && waitTime > agentProcess.TotalProcessorTime.TotalMilliseconds // ???
                && (debug || AgentConnectionTimeout > elapsed.ElapsedMilliseconds))
            {
                if (_agentStore.IsReady(agentId, out var agent))
                {
                    log.Debug($"Returning new agent {agentId:B}");

                    return agent;
                }
                Thread.Sleep(pollTime);
            }

            var msg = "Unable to acquire remote process agent";
            if (agentProcess.HasExited)
                msg += $" (exit code {agentProcess.ExitCode}). {GetAgentExitMessage(agentProcess.ExitCode)}";
            else
            {
                msg += $". The agent process started but did not connect to the engine within {elapsed.Elapsed.TotalSeconds:F0} seconds.";
                log.Error(msg);
                TerminateAgent(agentId);
            }

            throw new NUnitEngineException(msg);
        }

        /// <summary>
        /// Stops a locally owned agent when its process is still active.
        /// </summary>
        /// <remarks>
        /// A socket failure is accepted only when the local process has already exited
        /// successfully. Other stop failures are logged and propagated so the agency
        /// retains ownership for a later release attempt. The runner remains responsible
        /// for combining unload and stop failures.
        /// </remarks>
        public void ReturnAgent(ITestAgent agent)
        {
            // ??? Throw if not our agent?
            if (_agentStore.IsAgentActive(agent.Id, out Process? process))
                try
                {
                    log.Debug("Stopping local agent");
                    agent.Stop();
                }
                // If querying process state fails, the filter leaves the original stop failure intact.
                catch (SocketException) when (process.HasExited && process.ExitCode == 0)
                {
                    log.Warning("Agent connection was forcibly closed after the local process exited successfully.");
                }
                catch (Exception e)
                {
                    log.Error("Failed to stop the local agent." + Environment.NewLine + ExceptionHelper.BuildMessageAndStackTrace(e));
                    throw;
                }
        }

        #endregion

        #region ITestAgency Implementation

        public void Register(ITestAgent agent)
        {
            log.Debug($"Registered agent {agent.Id:B}");
            _agentStore.Register(agent);
        }

        #endregion

        #region Service Overrides

        public override void StartService()
        {
            base.StartService();
            try
            {
                _extensionService = ServiceContext.GetService<ExtensionService>().ShouldNotBeNull();
                _tcpTransport.Start();
                base.StartService();
            }
            catch
            {
                Status = ServiceStatus.Error;
                throw;
            }
        }

        public override void StopService()
        {
            _tcpTransport.Stop();
            base.StopService();
        }

        #endregion

        /// <summary>
        /// Gets enabled launchers ordered by target runtime. Read the current state
        /// for each query because extensions may be enabled or disabled after discovery.
        /// </summary>
        internal List<ExtensionNode> LauncherNodes
        {
            get
            {
                Guard.OperationValid(_extensionService is not null, "LauncherNodes property may not be accessed before TestAgency service is started");

                // Filter before sorting: a launcher without runtime metadata may need
                // to be instantiated in order to establish its sort position.
                var launcherNodes = _extensionService.GetExtensionNodes(AGENT_LAUNCHERS_PATH)
                    .Where(node => node.Enabled).ToList();

                launcherNodes.Sort((l1, l2) =>
                {
                    var s1 = l1.GetValues("TargetFramework").FirstOrDefault();
                    var fn1 = s1 is not null ? new FrameworkName(s1) : GetLauncherInstance(l1).AgentInfo.TargetRuntime;
                    var s2 = l2.GetValues("TargetFramework").FirstOrDefault();
                    var fn2 = s2 is not null ? new FrameworkName(s2) : GetLauncherInstance(l2).AgentInfo.TargetRuntime;

                    int result = fn1.Identifier.CompareTo(fn2.Identifier);
                    if (result == 0)
                        result = fn1.Version.CompareTo(fn2.Version);

                    return result;
                });

                return launcherNodes;
            }
        }

        /// <summary>
        /// Checks launcher metadata against the selected execution runtime, falling back
        /// to the assembly target only when runtime selection has not yet occurred.
        /// </summary>
        internal static bool CanCreateAgent(ExtensionNode node, TestPackage package)
        {
            if (!node.Enabled || RuntimeFrameworkService.GetRequestedFrameworkDiagnostic(package) is not null)
                return false;

            // Newer implementations use a TargetFramework property to avoid
            // intantiating any agents, which will not be used.
            var runtimes = node.GetValues("TargetFramework");

            // If there is no property, we have to instantiate it to check.
            if (!runtimes.Any())
            {
                var launcher = GetLauncherInstance(node);
                return launcher is not null && launcher.CanCreateAgent(package);
            }

            // The property is present, so no instantiation is needed.
            var agentTarget = new FrameworkName(runtimes.First());
            log.Debug($"Agent {node.TypeName} targets {agentTarget}");
            if (agentTarget.Identifier == FrameworkIdentifiers.NetFramework && !Platform.IsWindows)
                return false;

            var packageTargetSetting =
                package.Settings.GetValueOrDefault(SettingDefinitions.TargetFrameworkName);
            if (string.IsNullOrEmpty(packageTargetSetting))
                packageTargetSetting = package.Settings.GetValueOrDefault(SettingDefinitions.ImageTargetFrameworkName);

            if (!string.IsNullOrEmpty(packageTargetSetting))
            {
                var packageTarget = new FrameworkName(packageTargetSetting);
                return agentTarget.Identifier == packageTarget.Identifier
                    && agentTarget.Version.Major >= packageTarget.Version.Major;
            }

            var packageRuntimeVersion =
                package.Settings.GetValueOrDefault(SettingDefinitions.ImageRuntimeVersion);
            if (!string.IsNullOrEmpty(packageRuntimeVersion))
                return agentTarget.Identifier == FrameworkIdentifiers.NetFramework &&
                    new Version(packageRuntimeVersion).Major <= agentTarget.Version.Major;

            return false;
        }

        private static IAgentLauncher GetLauncherInstance(ExtensionNode node)
        {
            var launcher = node.ExtensionObject as IAgentLauncher;
            if (launcher is not null)
                return launcher;

            throw new NUnitEngineException("Internal Error: Expected an IAgentLancher");
        }

        internal virtual Process CreateAgentProcess(Guid agentId, string agencyUrl, TestPackage package)
        {
            Guard.ArgumentNotNull(_extensionService is not null, "CreateAgentProcess may not be called before TestAgency service is started");

            // Check to see if a specific agent was selected
            string requestedAgent = package.Settings.GetValueOrDefault(SettingDefinitions.RequestedAgentName);
            bool specificAgentRequested = !string.IsNullOrEmpty(requestedAgent);
            string requestedRuntime = package.Settings.GetValueOrDefault(SettingDefinitions.RequestedFrameworkName);
            bool specificRuntimeRequested = !string.IsNullOrEmpty(requestedRuntime);

            foreach (var node in LauncherNodes)
            {
                if (specificAgentRequested && node.TypeName != requestedAgent)
                    continue;

                if (specificRuntimeRequested)
                {
                    var requestedFrameworkName = new FrameworkName(requestedRuntime);
                    var runtimes = node.GetValues("TargetFramework");
                    if (!runtimes.Any() || new RuntimeFramework(runtimes.First()).FrameworkName != requestedFrameworkName)
                        continue;
                }

                if (!CanCreateAgent(node, package))
                    continue;

                var launcher = GetLauncherInstance(node);

                var launcherName = launcher.GetType().Name;
                log.Info($"Selected launcher {launcherName}");
                package.ApplySetting(SettingDefinitions.SelectedAgentName.WithValue(launcherName), false);
                return launcher.CreateAgent(agentId, agencyUrl, package);
            }

            if (specificAgentRequested)
                throw new NUnitEngineException($"The requested launcher {requestedAgent} cannot load package {package.Name}");
            else if (specificRuntimeRequested)
                throw new NUnitEngineException($"No agent available to run {package.Name} under {requestedRuntime}");
            else
                throw new NUnitEngineException($"No agent available for {package.Name}");
        }

        internal void OnAgentExit(Process process)
        {
            if (_agentProcessIndex.TryGetValue(process, out var agentId) &&
                _agentStore.MarkExited(agentId) is ITestAgent agent)
            {
                if (process.HasExited && process.ExitCode != 0 && !_terminatedAgents.ContainsKey(agentId))
                    FireAgentExitedEvent(agent, GetAgentExitMessage(process.ExitCode), process.ExitCode);
            }
        }

        /// <summary>
        /// Kill the process of an active agent and wait for it to exit.
        /// The exit is not reported through AgentExited, since it was requested.
        /// </summary>
        /// <returns>True if the process has exited, otherwise false.</returns>
        internal bool TerminateAgent(Guid agentId)
        {
            if (!_agentStore.IsAgentActive(agentId, out Process? process))
                return false;

            // Recorded before the kill, because the exit callback may run first.
            _terminatedAgents[agentId] = true;

            try
            {
                log.Info($"Terminating agent {agentId:B}");

                try
                {
                    if (!process.HasExited)
                        process.Kill();
                }
                catch (InvalidOperationException)
                {
                    // The process exited between the check and the kill.
                    // If there is no native process at all, WaitForExit throws below.
                }

                if (!process.WaitForExit(WAIT_FOR_TERMINATION))
                {
                    log.Error($"Agent {agentId:B} did not exit within {WAIT_FOR_TERMINATION} ms of being killed.");
                    _terminatedAgents.TryRemove(agentId, out _);
                    return false;
                }

                // The exit callback may not have run yet. Marking here means
                // a later ReturnAgent won't try to stop the dead agent.
                _agentStore.MarkTerminated(agentId);
                return true;
            }
            catch (Exception e)
            {
                log.Error($"Failed to terminate agent {agentId:B}." + Environment.NewLine + ExceptionHelper.BuildMessageAndStackTrace(e));
                _terminatedAgents.TryRemove(agentId, out _);
                return false;
            }
        }

        private void FireAgentExitedEvent(ITestAgent agent, string? message, int exitCode)
        {
            var args = new AgentExitedEventArgs(agent, message, exitCode);
            AgentExited?.Invoke(this, args);
        }

        internal string? GetAgentExitMessage(Guid agentId)
        {
            if (!_agentStore.TryGetAgentProcess(agentId, out var process))
                return null;

            try
            {
                // A broken connection may be observed just before the native process exits.
                // Bound the diagnostic wait and do not hold the store lock while waiting.
                if (!process.WaitForExit(1000))
                    return null;

                int exitCode = process.ExitCode;
                string message = $"Remote test agent exited with exit code {exitCode}.";
                return exitCode == AgentExitCodes.OK ? message : message + " " + GetAgentExitMessage(exitCode);
            }
            catch (InvalidOperationException)
            {
                // A missing native association must not replace the original run failure.
                return null;
            }
        }

        internal static string GetAgentExitMessage(int exitCode)
        {
            switch (exitCode)
            {
                case AgentExitCodes.OK:
                    return "Remote test agent exited before registering.";
                case AgentExitCodes.PARENT_PROCESS_TERMINATED:
                    return "Remote test agent believes agency process has exited.";
                case AgentExitCodes.UNEXPECTED_EXCEPTION:
                    return "Unhandled exception on remote test agent. " +
                           "To debug, try using --trace=debug to output logs.";
                case AgentExitCodes.FAILED_TO_START_REMOTE_AGENT:
                    return "Failed to start remote test agent.";
                case AgentExitCodes.DEBUGGER_SECURITY_VIOLATION:
                    return "Debugger could not be started on remote agent due to System.Security.Permissions.UIPermission not being set.";
                case AgentExitCodes.DEBUGGER_NOT_IMPLEMENTED:
                    return "Debugger could not be started on remote agent as not available on platform.";
                case AgentExitCodes.UNABLE_TO_LOCATE_AGENCY:
                    return "Remote test agent unable to locate agency process.";
                default:
                    return $"Remote test agent exited with non-zero exit code {exitCode}";
            }
        }
    }
}
