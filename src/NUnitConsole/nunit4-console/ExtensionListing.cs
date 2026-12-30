// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Versioning;
using NUnit.Common;
using NUnit.Engine;
using NUnit.Engine.Services;
using NUnit.Extensibility;

namespace NUnit.ConsoleRunner
{
    /// <summary>
    /// The extensions the console lists. The engine's own come from the engine.
    /// Those hosted by agents, such as framework drivers, are found here with a
    /// separate ExtensionManager, searching the way an agent does with the
    /// extension points of an agent's nunit.agent.core.dll. They are only listed:
    /// nothing is created. The engine finds the same extensions without an
    /// extension point and reports them as Unknown, so those copies are left out.
    /// </summary>
    internal sealed class ExtensionListing
    {
        private const string IN_PROCESS_AGENTS_PATH = "/NUnit/Engine/InProcessAgents";
        private const string AGENT_LAUNCHERS_PATH = "/NUnit/Engine/AgentLaunchers";
        private const string TARGET_FRAMEWORK_PROPERTY = "TargetFramework";

        // The search for agent extensions starts from the engine, which reaches
        // the same packages as an agent's own search, and uses the engine's
        // package prefix: Chocolatey packages are marked by VERIFICATION.txt.
        private static readonly Assembly ENGINE_ASSEMBLY = typeof(TestEngine).Assembly;
        private static readonly string PACKAGE_PREFIX =
            File.Exists(Path.Combine(Path.GetDirectoryName(ENGINE_ASSEMBLY.Location)!, "VERIFICATION.txt"))
                ? "nunit-extension-"
                : "NUnit.Extension.";

#if NETFRAMEWORK
        private static readonly FrameworkName CURRENT_RUNTIME = new FrameworkName(".NETFramework", new Version(4, 8));
#else
        private static readonly FrameworkName CURRENT_RUNTIME =
            new FrameworkName(".NETCoreApp", new Version(Environment.Version.Major, Environment.Version.Minor));
#endif

        private static readonly Logger log = InternalTrace.GetLogger(typeof(ExtensionListing));

        /// <summary>
        /// List the engine's extensions and those hosted by agents, using the
        /// nunit.agent.core.dll of an installed agent the console's runtime can load.
        /// Agents get the same extension directories and requests to enable or
        /// disable extensions from the engine, so the listing uses them too.
        /// </summary>
        /// <param name="engineService">The engine's extension service</param>
        /// <param name="extensionDirectories">The engine's extension directories</param>
        /// <param name="enabledExtensions">Extensions the user asked to enable</param>
        /// <param name="disabledExtensions">Extensions the user asked to disable</param>
        public ExtensionListing(
            IExtensionService engineService,
            IEnumerable<string> extensionDirectories,
            IEnumerable<string> enabledExtensions,
            IEnumerable<string> disabledExtensions)
            : this(engineService, FindAgentCore(engineService), extensionDirectories, enabledExtensions, disabledExtensions)
        {
        }

        /// <summary>
        /// List the engine's extensions and those hosted by agents, using a given
        /// nunit.agent.core.dll, or only the engine's if there is none.
        /// </summary>
        /// <param name="engineService">The engine's extension service</param>
        /// <param name="agentCorePath">The path to an agent's nunit.agent.core.dll, or null</param>
        /// <param name="extensionDirectories">The engine's extension directories</param>
        /// <param name="enabledExtensions">Extensions the user asked to enable</param>
        /// <param name="disabledExtensions">Extensions the user asked to disable, which wins over enabling</param>
        internal ExtensionListing(
            IExtensionService engineService,
            string? agentCorePath,
            IEnumerable<string>? extensionDirectories = null,
            IEnumerable<string>? enabledExtensions = null,
            IEnumerable<string>? disabledExtensions = null)
        {
            var enginePoints = engineService.ExtensionPoints.ToList();
            var engineExtensions = engineService.Extensions.ToList();

            var agentPoints = new List<ExtensionPointInfo>();
            var agentExtensions = new List<ExtensionInfo>();
            if (agentCorePath is not null)
            {
                var search = new AgentSearch(
                    agentCorePath,
                    extensionDirectories ?? Enumerable.Empty<string>(),
                    enabledExtensions ?? Enumerable.Empty<string>(),
                    disabledExtensions ?? Enumerable.Empty<string>());
                FindAgentExtensions(search, agentPoints, agentExtensions);
            }

            // Match by type name only: for a driver with builds for several
            // frameworks, the engine's copy may be a different build.
            var hostedByAgents = new HashSet<string>(agentExtensions.Select(e => e.TypeName));

            ExtensionPoints = enginePoints.Concat(agentPoints).ToList();
            Extensions = engineExtensions
                .Where(e => e.Status != ExtensionInfoStatus.Unknown || !hostedByAgents.Contains(e.TypeName))
                .Concat(agentExtensions)
                .ToList();
        }

        /// <summary>
        /// Gets the extension points, the engine's first, each with its extensions.
        /// </summary>
        public IReadOnlyList<ExtensionPointInfo> ExtensionPoints { get; }

        /// <summary>
        /// Gets all extensions, each listed once.
        /// </summary>
        public IReadOnlyList<ExtensionInfo> Extensions { get; }

        private static string? FindAgentCore(IExtensionService engineService)
        {
            var extensions = engineService.Extensions.ToList();

            return AgentCoreLocator.FindAgentCore(
                GetAgentAssemblies(extensions, IN_PROCESS_AGENTS_PATH),
                GetAgentAssemblies(extensions, AGENT_LAUNCHERS_PATH),
                CURRENT_RUNTIME);
        }

        private static List<AgentAssembly> GetAgentAssemblies(IEnumerable<ExtensionInfo> extensions, string path) =>
            extensions
                .Where(e => e.Path == path)
                .Select(e => new AgentAssembly(
                    e.AssemblyPath,
                    e.Properties.TryGetValue(TARGET_FRAMEWORK_PROPERTY, out var values) && values.Count > 0 ? values[0] : null))
                .ToList();

        /// <summary>
        /// Find the extensions hosted by agents. The agent's nunit.agent.core.dll
        /// is loaded from its bytes, outside any load context, so that an
        /// in-process agent loaded later still binds to its own copy. A failure
        /// is logged and leaves the agents' extensions unlisted.
        /// </summary>
        private static void FindAgentExtensions(AgentSearch search, List<ExtensionPointInfo> points, List<ExtensionInfo> extensions)
        {
            log.Info($"Finding extensions hosted by agents, using {search.AgentCorePath}");

            ExtensionManager? manager = null;
            try
            {
                var agentCore = Assembly.Load(File.ReadAllBytes(search.AgentCorePath));
                manager = CreateExtensionManager(agentCore);
                manager.FindExtensionPoints(agentCore);
                manager.FindExtensionAssemblies(ENGINE_ASSEMBLY);
                foreach (var directory in search.ExtensionDirectories)
                    manager.FindExtensionAssemblies(Path.GetFullPath(directory));
                manager.InstallExtensions();

                foreach (var typeName in search.EnabledExtensions)
                    manager.EnableExtension(typeName, true);
                foreach (var typeName in search.DisabledExtensions)
                    manager.EnableExtension(typeName, false);

                points.AddRange(manager.ExtensionPoints.Select(ExtensionInfoConverter.ToInfo));
                extensions.AddRange(manager.Extensions.Where(n => n.Status != ExtensionStatus.Unknown).Select(ExtensionInfoConverter.ToInfo));
            }
#pragma warning disable CA1031 // Listing must not stop the console
            catch (Exception ex)
#pragma warning restore CA1031
            {
                log.Warning($"Unable to list the extensions agents host: {ex.Message}");
                points.Clear();
                extensions.Clear();
            }
            finally
            {
                // Everything listed is a snapshot, so the files can be released now.
                manager?.Dispose();
            }
        }

        /// <summary>
        /// Create the manager that finds the extensions agents host. As in an agent, their
        /// HostVersion is compared with the version of nunit.agent.core. Agents may have
        /// different versions of it, but only the copy given here is used.
        /// </summary>
        /// <param name="agentCore">An agent's nunit.agent.core assembly</param>
        internal static ExtensionManager CreateExtensionManager(Assembly agentCore) =>
            new ExtensionManager
            {
                PackagePrefixes = [PACKAGE_PREFIX],
                HostAssembly = agentCore,

                // An agent may run a framework the console can't, so list extensions for all of them.
                IncludeAllTargetFrameworks = true
            };

        // What the search for the extensions agents host needs, as an agent gets it.
        private sealed class AgentSearch
        {
            public AgentSearch(
                string agentCorePath,
                IEnumerable<string> extensionDirectories,
                IEnumerable<string> enabledExtensions,
                IEnumerable<string> disabledExtensions)
            {
                AgentCorePath = agentCorePath;
                ExtensionDirectories = extensionDirectories.ToList();
                EnabledExtensions = enabledExtensions.ToList();
                DisabledExtensions = disabledExtensions.ToList();
            }

            public string AgentCorePath { get; }

            public IReadOnlyList<string> ExtensionDirectories { get; }

            public IReadOnlyList<string> EnabledExtensions { get; }

            public IReadOnlyList<string> DisabledExtensions { get; }
        }
    }
}
