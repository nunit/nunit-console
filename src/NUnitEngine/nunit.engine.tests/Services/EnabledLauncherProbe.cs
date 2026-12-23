// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System;
using System.Diagnostics;
using System.Runtime.Versioning;
using NUnit.Engine.Extensibility;
using NUnit.Extensibility;

namespace NUnit.Engine.Services
{
    /// <summary>
    /// The enabled, compatible alternative to the earlier-runtime disabled launcher.
    /// Its process is never started by the selection tests.
    /// </summary>
    [Extension(Path = "/NUnit/Engine/AgentLaunchers")]
    [ExtensionProperty("TargetFramework", RUNTIME)]
    public sealed class EnabledLauncherProbe : IAgentLauncher
    {
#if NETFRAMEWORK
        internal const string RUNTIME = ".NETFramework,Version=v4.5";
#else
        internal const string RUNTIME = ".NETCoreApp,Version=v9.0";
#endif

        public TestAgentInfo AgentInfo => new TestAgentInfo(
            typeof(EnabledLauncherProbe).FullName!, TestAgentType.LocalProcess, new FrameworkName(RUNTIME));

        public bool CanCreateAgent(TestPackage package) => true;

        public Process CreateAgent(Guid agentId, string agencyUrl, TestPackage package) => new Process();
    }
}
