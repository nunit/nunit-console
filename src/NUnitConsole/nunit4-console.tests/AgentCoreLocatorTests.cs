// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System;
using System.IO;
using System.Runtime.Versioning;
using NUnit.Framework;

namespace NUnit.ConsoleRunner
{
    /// <summary>
    /// The console reads the extension points that agents host from an agent's
    /// nunit.agent.core.dll. It takes it from beside an in-process agent whose
    /// runtime the console can load, or else from the agent folder of a launcher's
    /// package, where agents built on NUnit.Agent.Core keep it.
    /// </summary>
    public class AgentCoreLocatorTests
    {
        private const string NET462 = ".NETFramework,Version=v4.6.2";
        private const string NET80 = ".NETCoreApp,Version=v8.0";
        private const string NET10 = ".NETCoreApp,Version=v10.0";
        private const string NET11 = ".NETCoreApp,Version=v11.0";

        private static readonly FrameworkName NETFRAMEWORK_RUNTIME = new FrameworkName(".NETFramework,Version=v4.8");
        private static readonly FrameworkName NET10_RUNTIME = new FrameworkName(NET10);

        private string _root = null!;

        [SetUp]
        public void CreateRoot()
        {
            _root = Path.Combine(Path.GetTempPath(), "nunit-agent-core-locator-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
        }

        [TearDown]
        public void RemoveRoot()
        {
            Directory.Delete(_root, true);
        }

        // Creates an agent package with an agent folder holding the agent and,
        // optionally, nunit.agent.core.dll. Returns the package's tools folder.
        private string CreateAgentPackage(string name, bool withAgentCore = true)
        {
            var tools = Path.Combine(_root, name, "tools");
            var agent = Path.Combine(tools, "agent");
            Directory.CreateDirectory(agent);
            Directory.CreateDirectory(Path.Combine(tools, "net462"));
            File.WriteAllText(Path.Combine(agent, name + ".exe"), string.Empty);
            if (withAgentCore)
                File.WriteAllText(Path.Combine(agent, "nunit.agent.core.dll"), string.Empty);
            return tools;
        }

        private static string InProcessAgent(string tools, string name) => Path.Combine(tools, "agent", name + ".exe");
        private static string Launcher(string tools, string name) => Path.Combine(tools, "net462", name + "-launcher.dll");
        private static string AgentCore(string tools) => Path.Combine(tools, "agent", "nunit.agent.core.dll");

        [Test]
        public void InProcessAgentForTheRuntimeIsUsed()
        {
            var net462 = CreateAgentPackage("net462-agent");
            var net10 = CreateAgentPackage("net10-agent");
            var inProcess = new[]
            {
                new AgentAssembly(InProcessAgent(net462, "net462-agent"), NET462),
                new AgentAssembly(InProcessAgent(net10, "net10-agent"), NET10),
            };

            Assert.That(AgentCoreLocator.FindAgentCore(inProcess, [], NETFRAMEWORK_RUNTIME), Is.SamePath(AgentCore(net462)));
            Assert.That(AgentCoreLocator.FindAgentCore(inProcess, [], NET10_RUNTIME), Is.SamePath(AgentCore(net10)));
        }

        [Test]
        public void HighestVersionTheRuntimeCanLoadIsUsed()
        {
            var net80 = CreateAgentPackage("net80-agent");
            var net10 = CreateAgentPackage("net10-agent");
            var net11 = CreateAgentPackage("net11-agent");
            var inProcess = new[]
            {
                new AgentAssembly(InProcessAgent(net80, "net80-agent"), NET80),
                new AgentAssembly(InProcessAgent(net11, "net11-agent"), NET11),
                new AgentAssembly(InProcessAgent(net10, "net10-agent"), NET10),
            };

            Assert.That(AgentCoreLocator.FindAgentCore(inProcess, [], NET10_RUNTIME), Is.SamePath(AgentCore(net10)));
        }

        [Test]
        public void LauncherPackageIsUsedWhenNoInProcessAgentMatches()
        {
            var net10 = CreateAgentPackage("net10-agent");
            var net80 = CreateAgentPackage("net80-agent");
            var inProcess = new[] { new AgentAssembly(InProcessAgent(net10, "net10-agent"), NET10) };
            var launchers = new[] { new AgentAssembly(Launcher(net80, "net80-agent"), NET80) };

            Assert.That(AgentCoreLocator.FindAgentCore(inProcess, launchers, new FrameworkName(".NETCoreApp,Version=v9.0")),
                Is.SamePath(AgentCore(net80)));
        }

        [Test]
        public void InProcessAgentIsPreferredToLauncher()
        {
            var inProcessPackage = CreateAgentPackage("net10-agent");
            var launcherPackage = CreateAgentPackage("other-net10-agent");
            var inProcess = new[] { new AgentAssembly(InProcessAgent(inProcessPackage, "net10-agent"), NET10) };
            var launchers = new[] { new AgentAssembly(Launcher(launcherPackage, "other-net10-agent"), NET10) };

            Assert.That(AgentCoreLocator.FindAgentCore(inProcess, launchers, NET10_RUNTIME), Is.SamePath(AgentCore(inProcessPackage)));
        }

        [Test]
        public void AgentWithoutAgentCoreIsSkipped()
        {
            var thirdParty = CreateAgentPackage("third-party-agent", withAgentCore: false);
            var ours = CreateAgentPackage("net80-agent");
            var launchers = new[]
            {
                new AgentAssembly(Launcher(thirdParty, "third-party-agent"), NET10),
                new AgentAssembly(Launcher(ours, "net80-agent"), NET80),
            };

            Assert.That(AgentCoreLocator.FindAgentCore([], launchers, NET10_RUNTIME), Is.SamePath(AgentCore(ours)));
        }

        [Test]
        public void NothingIsFoundWhenNoAgentMatchesTheRuntime()
        {
            var net462 = CreateAgentPackage("net462-agent");
            var inProcess = new[] { new AgentAssembly(InProcessAgent(net462, "net462-agent"), NET462) };
            var launchers = new[] { new AgentAssembly(Launcher(net462, "net462-agent"), NET462) };

            Assert.That(AgentCoreLocator.FindAgentCore(inProcess, launchers, NET10_RUNTIME), Is.Null);
        }

        [Test]
        public void AgentWithoutTargetFrameworkIsSkipped()
        {
            var package = CreateAgentPackage("unknown-agent");
            var inProcess = new[] { new AgentAssembly(InProcessAgent(package, "unknown-agent"), null) };

            Assert.That(AgentCoreLocator.FindAgentCore(inProcess, [], NET10_RUNTIME), Is.Null);
        }
    }
}
