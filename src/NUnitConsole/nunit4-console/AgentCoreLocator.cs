// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;

namespace NUnit.ConsoleRunner
{
    /// <summary>
    /// The location and target framework of an agent launcher's assembly.
    /// </summary>
    internal sealed class AgentLauncherAssembly
    {
        public AgentLauncherAssembly(string assemblyPath, string? targetFramework)
        {
            AssemblyPath = assemblyPath;
            TargetFramework = targetFramework;
        }

        public string AssemblyPath { get; }

        public string? TargetFramework { get; }
    }

    /// <summary>
    /// Finds an agent's nunit.agent.core.dll, from which the console reads the
    /// extension points that agents host.
    /// </summary>
    internal static class AgentCoreLocator
    {
        internal const string AGENT_CORE = "nunit.agent.core.dll";

        /// <summary>
        /// Find nunit.agent.core.dll for an agent whose target framework the
        /// runtime can load. Agents built on NUnit.Agent.Core keep it in the agent
        /// directory of the launcher's package. The highest target framework
        /// version the runtime can load is preferred.
        /// </summary>
        /// <param name="launchers">The installed agent launchers</param>
        /// <param name="runtime">The runtime the console is running under</param>
        /// <returns>The path to nunit.agent.core.dll, or null if none was found</returns>
        public static string? FindAgentCore(IEnumerable<AgentLauncherAssembly> launchers, FrameworkName runtime)
        {
            var candidates = launchers
                .Select(launcher => new { Launcher = launcher, Framework = ParseFramework(launcher.TargetFramework) })
                .Where(c => c.Framework is not null
                    && c.Framework.Identifier == runtime.Identifier
                    && c.Framework.Version <= runtime.Version)
                .OrderByDescending(c => c.Framework!.Version);

            foreach (var candidate in candidates)
            {
                var directory = LauncherAgentDirectory(candidate.Launcher.AssemblyPath);
                if (directory is null)
                    continue;

                var agentCore = Path.Combine(directory, AGENT_CORE);
                if (File.Exists(agentCore))
                    return agentCore;
            }

            return null;
        }

        // A launcher is in a framework directory of its package's tools
        // directory, and the agent is in the agent directory beside it.
        private static string? LauncherAgentDirectory(string launcherPath)
        {
            var toolsDirectory = Path.GetDirectoryName(Path.GetDirectoryName(launcherPath));
            return toolsDirectory is null ? null : Path.Combine(toolsDirectory, "agent");
        }

        private static FrameworkName? ParseFramework(string? targetFramework)
        {
            if (string.IsNullOrEmpty(targetFramework))
                return null;

            try
            {
                return new FrameworkName(targetFramework);
            }
            catch (ArgumentException)
            {
                return null;
            }
        }
    }
}
