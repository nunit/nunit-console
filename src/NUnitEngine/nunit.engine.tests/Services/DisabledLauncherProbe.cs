// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System;
using System.Diagnostics;
using System.Runtime.Versioning;
using NUnit.Engine.Extensibility;
using NUnit.Extensibility;

namespace NUnit.Engine.Services
{
    /// <summary>
    /// A launcher with an earlier compatible target runtime than the real launcher
    /// staged for this test host. The tests create but never start its process.
    /// </summary>
    [Extension(Path = "/NUnit/Engine/AgentLaunchers", Enabled = false)]
    [ExtensionProperty("TargetFramework", RUNTIME)]
    public sealed class DisabledLauncherProbe : IAgentLauncher
    {
#if NETFRAMEWORK
        internal const string RUNTIME = ".NETFramework,Version=v4.0";
#else
        internal const string RUNTIME = ".NETCoreApp,Version=v8.0";
#endif

        public TestAgentInfo AgentInfo => new TestAgentInfo(
            typeof(DisabledLauncherProbe).FullName!, TestAgentType.LocalProcess, new FrameworkName(RUNTIME));

        public bool CanCreateAgent(TestPackage package) => true;

        public Process CreateAgent(Guid agentId, string agencyUrl, TestPackage package) => new Process();
    }
}
