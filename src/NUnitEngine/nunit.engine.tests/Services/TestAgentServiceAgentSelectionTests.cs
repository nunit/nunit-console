// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System;
using System.Runtime.Versioning;
using NUnit.Common;
using NUnit.Engine.Runners;
using NUnit.Framework;
using NSubstitute;

namespace NUnit.Engine.Services
{
    /// <summary>
    /// Tests selection of an agent by name and by type, using the RequestedAgentName
    /// and RequestedAgentType settings. When a name is requested, only the provider
    /// that publishes an agent with that name is consulted. When a type is requested,
    /// only providers that publish an agent of that type are consulted.
    /// </summary>
    public class TestAgentServiceAgentSelectionTests
    {
        private static readonly FrameworkName NET10 = new FrameworkName(".NETCoreApp", new Version(10, 0));

        private TestPackage _package;
        private ITestAgent _agentA;
        private ITestAgent _agentB;
        private ITestAgentProvider _providerA;
        private ITestAgentProvider _providerB;
        private ServiceContext _services;

        private TestAgentService _agency => _services.GetService<TestAgentService>();

        [SetUp]
        public void SetUp()
        {
            _package = new TestPackage("test-assembly.dll").SubPackages[0];
            _package.AddSetting(SettingDefinitions.TargetFrameworkName.WithValue(NET10.FullName), false);

            _agentA = CreateAgent();
            _agentB = CreateAgent();
            _providerA = CreateProvider("AgentA", TestAgentType.LocalProcess, _agentA);
            _providerB = CreateProvider("AgentB", TestAgentType.InProcess, _agentB);

            // Provider A is registered first, so it wins when no name is requested.
            _services = new ServiceContext();
            _services.Add((IService)Substitute.For<ITestRunnerFactory, IService>());
            _services.Add((IService)_providerA);
            _services.Add((IService)_providerB);
            _services.Add(new TestAgentService());
            _services.ServiceManager.StartServices();
        }

        [TearDown]
        public void TearDown()
        {
            _services.ServiceManager.Dispose();
        }

        [Test]
        public void GetAgent_NameRequested_UsesOwningProviderOnly()
        {
            RequestAgent("AgentB");

            Assert.That(_agency.GetAgent(_package), Is.SameAs(_agentB));
            _providerA.DidNotReceiveWithAnyArgs().IsAgentAvailable(default!);
            _providerA.DidNotReceiveWithAnyArgs().GetAgent(default!);
        }

        [Test]
        public void GetAgent_UnknownNameRequested_Throws()
        {
            RequestAgent("NoSuchAgent");

            Assert.That(() => _agency.GetAgent(_package),
                Throws.InvalidOperationException.With.Message.Contains("NoSuchAgent"));
            _providerA.DidNotReceiveWithAnyArgs().GetAgent(default!);
            _providerB.DidNotReceiveWithAnyArgs().GetAgent(default!);
        }

        [Test]
        public void GetAgent_OwningProviderCannotRunPackage_ThrowsWithoutFallback()
        {
            RequestAgent("AgentB");
            _providerB.IsAgentAvailable(_package).Returns(false);

            Assert.That(() => _agency.GetAgent(_package),
                Throws.InvalidOperationException.With.Message.Contains("AgentB"));
            _providerA.DidNotReceiveWithAnyArgs().GetAgent(default!);
            _providerB.DidNotReceiveWithAnyArgs().GetAgent(default!);
        }

        [Test]
        public void GetAgent_NoNameRequested_UsesFirstAvailableProvider()
        {
            Assert.That(_agency.GetAgent(_package), Is.SameAs(_agentA));
            _providerB.DidNotReceiveWithAnyArgs().GetAgent(default!);
        }

        [TestCase(".NETFramework,Version=v4.6.2", ".NETCoreApp,Version=v10.0")]
        [TestCase(".NETCoreApp,Version=v8.0", ".NETFramework,Version=v4.6.2")]
        [TestCase(".NETCoreApp,Version=v11.0", ".NETCoreApp,Version=v10.0")]
        [TestCase(".NETFramework,Version=v4.6.2", ".NETFramework,Version=v3.5")]
        public void IncompatibleRequestedFrameworkIsRejectedBeforeAcquiringAgent(string image, string requested)
        {
            SetRequestedFramework(image, requested);
            _providerA.GetAgentsForPackage(_package).Returns(_providerA.AvailableAgents);

            Assert.That(_agency.IsAgentAvailable(_package), Is.False);
            Assert.That(_agency.GetAgentsForPackage(_package), Is.Empty);
            Assert.That(() => _agency.GetAgent(_package), Throws.InvalidOperationException
                .With.Message.Contains(requested).And.Message.Contains(image));
            _providerA.DidNotReceiveWithAnyArgs().GetAgent(default!);
            _providerB.DidNotReceiveWithAnyArgs().GetAgent(default!);
        }

        [TestCase(".NETCoreApp,Version=v5.0", ".NETCoreApp,Version=v8.0")]
        [TestCase(".NETCoreApp,Version=v8.0", ".NETCoreApp,Version=v10.0")]
        [TestCase(".NETFramework,Version=v2.0", ".NETFramework,Version=v4.6.2")]
        [TestCase(".NETFramework,Version=v3.5", ".NETFramework,Version=v4.6.2")]
        [TestCase(".NETFramework,Version=v4.8", ".NETFramework,Version=v4.6.2")]
        public void CompatibleRequestedFrameworkAllowsAgentSelection(string image, string requested)
        {
            SetRequestedFramework(image, requested);

            Assert.That(_agency.IsAgentAvailable(_package), Is.True);
            Assert.That(_agency.GetAgent(_package), Is.SameAs(_agentA));
        }

        [Test]
        public void LegacyImageRuntimeWithoutTargetFrameworkAllowsFrameworkFourAgent()
        {
            const string requested = ".NETFramework,Version=v4.6.2";
            _package.ApplySetting(SettingDefinitions.ImageRuntimeVersion.WithValue("2.0.50727"), false);
            _package.ApplySetting(SettingDefinitions.RequestedFrameworkName.WithValue(requested), false);
            _package.ApplySetting(SettingDefinitions.TargetFrameworkName.WithValue(requested), false);

            Assert.That(_agency.IsAgentAvailable(_package), Is.True);
            Assert.That(_agency.GetAgent(_package), Is.SameAs(_agentA));
        }

        private void SetRequestedFramework(string image, string requested)
        {
            _package.ApplySetting(SettingDefinitions.ImageTargetFrameworkName.WithValue(image), false);
            _package.ApplySetting(SettingDefinitions.RequestedFrameworkName.WithValue(requested), false);
            _package.ApplySetting(SettingDefinitions.TargetFrameworkName.WithValue(requested), false);
        }

        [Test]
        public void GetAgent_FrameworkPackageCanUseRemoteProvider()
        {
            var framework = new FrameworkName(".NETFramework", new Version(4, 6, 2));
            _package.ApplySetting(SettingDefinitions.TargetFrameworkName.WithValue(framework.FullName), false);
            _providerA.IsAgentAvailable(_package).Returns(false);
            _providerB.AvailableAgents.Returns(new[]
            {
                new TestAgentInfo("AgentB", TestAgentType.RemoteProcess, framework)
            });

            Assert.That(_agency.GetAgent(_package), Is.SameAs(_agentB));
            Assert.That(_package.Settings.GetValueOrDefault(SettingDefinitions.SelectedAgentType), Is.EqualTo("RemoteProcess"));
        }

        [TestCase("AgentB", true, true, ExpectedResult = true)]
        [TestCase("AgentB", true, false, ExpectedResult = false)]
        [TestCase("NoSuchAgent", true, true, ExpectedResult = false)]
        public bool IsAgentAvailable_NameRequested_ReflectsOwningProviderOnly(
            string requestedAgent, bool providerAAvailable, bool providerBAvailable)
        {
            RequestAgent(requestedAgent);
            _providerA.IsAgentAvailable(_package).Returns(providerAAvailable);
            _providerB.IsAgentAvailable(_package).Returns(providerBAvailable);

            return _agency.IsAgentAvailable(_package);
        }

        [Test]
        public void ReturnAgent_AfterNamedSelection_GoesToOwningProvider()
        {
            RequestAgent("AgentB");
            _agency.GetAgent(_package);

            _agency.ReturnAgent(_agentB);

            _providerB.Received(1).ReturnAgent(_agentB);
            _providerA.DidNotReceiveWithAnyArgs().ReturnAgent(default!);
            Assert.That(_agency.IsAgentActive(_agentB.Id), Is.False);
        }

        [Test]
        public void GetAgent_TypeRequested_UsesProvidersOfThatTypeOnly()
        {
            RequestAgentType("InProcess");

            Assert.That(_agency.GetAgent(_package), Is.SameAs(_agentB));
            _providerA.DidNotReceiveWithAnyArgs().IsAgentAvailable(default!);
            _providerA.DidNotReceiveWithAnyArgs().GetAgent(default!);
        }

        [Test]
        public void GetAgent_TypeRequestedButNoProviderOfThatType_Throws()
        {
            RequestAgentType("RemoteProcess");

            Assert.That(() => _agency.GetAgent(_package),
                Throws.InvalidOperationException.With.Message.Contains("RemoteProcess"));
            _providerA.DidNotReceiveWithAnyArgs().GetAgent(default!);
            _providerB.DidNotReceiveWithAnyArgs().GetAgent(default!);
        }

        // Enum.TryParse also accepts numbers and comma-separated names, and Any is only the
        // enum's zero value, not a type of agent. None of these may be requested.
        [TestCase("Sideways")]
        [TestCase("2")]
        [TestCase("7")]
        [TestCase("InProcess, LocalProcess")]
        [TestCase("Any")]
        public void GetAgent_UnknownTypeRequested_Throws(string requestedType)
        {
            RequestAgentType(requestedType);

            Assert.That(() => _agency.GetAgent(_package),
                Throws.InvalidOperationException.With.Message.EqualTo(
                    $"Unknown agent type '{requestedType}'. Valid types are InProcess, LocalProcess and RemoteProcess. Leave RequestedAgentType empty to accept the default."));
            _providerA.DidNotReceiveWithAnyArgs().GetAgent(default!);
            _providerB.DidNotReceiveWithAnyArgs().GetAgent(default!);
        }

        [Test]
        public void GetAgent_NameAndMatchingTypeRequested_UsesNamedAgent()
        {
            RequestAgent("AgentB");
            RequestAgentType("InProcess");

            Assert.That(_agency.GetAgent(_package), Is.SameAs(_agentB));
        }

        [Test]
        public void GetAgent_NameAndConflictingTypeRequested_Throws()
        {
            RequestAgent("AgentB");
            RequestAgentType("LocalProcess");

            Assert.That(() => _agency.GetAgent(_package),
                Throws.InvalidOperationException.With.Message.EqualTo("Agent 'AgentB' is not of the requested agent type 'LocalProcess'."));
            _providerA.DidNotReceiveWithAnyArgs().GetAgent(default!);
            _providerB.DidNotReceiveWithAnyArgs().GetAgent(default!);
        }

        // The type must belong to the named agent, not just to another agent of the same provider.
        [Test]
        public void GetAgent_NameRequestedWithTypeOfAnotherAgentFromSameProvider_Throws()
        {
            _providerB.AvailableAgents.Returns(new[]
            {
                new TestAgentInfo("AgentB", TestAgentType.InProcess, NET10),
                new TestAgentInfo("AgentB2", TestAgentType.LocalProcess, NET10)
            });
            RequestAgent("AgentB");
            RequestAgentType("LocalProcess");

            Assert.That(() => _agency.GetAgent(_package),
                Throws.InvalidOperationException.With.Message.EqualTo("Agent 'AgentB' is not of the requested agent type 'LocalProcess'."));
            _providerB.DidNotReceiveWithAnyArgs().GetAgent(default!);
        }

        [TestCase(null, "InProcess", ExpectedResult = true)]
        [TestCase(null, "LocalProcess", ExpectedResult = true)]
        [TestCase(null, "RemoteProcess", ExpectedResult = false)]
        [TestCase(null, "Sideways", ExpectedResult = false)]
        [TestCase(null, "2", ExpectedResult = false)]
        [TestCase(null, "Any", ExpectedResult = false)]
        [TestCase("AgentB", "Any", ExpectedResult = false)]
        [TestCase("AgentB", "InProcess", ExpectedResult = true)]
        [TestCase("AgentB", "LocalProcess", ExpectedResult = false)]
        public bool IsAgentAvailable_TypeRequested(string? requestedAgent, string requestedType)
        {
            if (requestedAgent is not null)
                RequestAgent(requestedAgent);
            RequestAgentType(requestedType);

            return _agency.IsAgentAvailable(_package);
        }

        [TestCase(null, "LocalProcess")]
        [TestCase("InProcess", "InProcess")]
        public void GetAgent_SetsSelectedAgentType(string? requestedType, string expectedType)
        {
            if (requestedType is not null)
                RequestAgentType(requestedType);

            _agency.GetAgent(_package);

            Assert.That(_package.Settings.GetValueOrDefault(SettingDefinitions.SelectedAgentType), Is.EqualTo(expectedType));
        }

        // LocalProcessAgentProvider publishes launchers by full type name but records the
        // short name as SelectedAgentName, so the recorded name may not match a published one.
        [Test]
        public void GetAgent_SelectedNameNotPublished_SetsTypeFromProvider()
        {
            _providerA.GetAgent(_package).Returns(_ =>
            {
                _package.ApplySetting(SettingDefinitions.SelectedAgentName.WithValue("ShortName"), false);
                return _agentA;
            });

            _agency.GetAgent(_package);

            Assert.That(_package.Settings.GetValueOrDefault(SettingDefinitions.SelectedAgentType), Is.EqualTo("LocalProcess"));
        }

        private void RequestAgent(string agentName)
        {
            _package.AddSetting(SettingDefinitions.RequestedAgentName.WithValue(agentName), false);
        }

        private void RequestAgentType(string agentType)
        {
            _package.AddSetting(SettingDefinitions.RequestedAgentType.WithValue(agentType), false);
        }

        private static ITestAgent CreateAgent()
        {
            var agent = Substitute.For<ITestAgent>();
            agent.Id.Returns(Guid.NewGuid());
            return agent;
        }

        private ITestAgentProvider CreateProvider(string agentName, TestAgentType agentType, ITestAgent agent)
        {
            var provider = Substitute.For<ITestAgentProvider, IService>();
            provider.AvailableAgents.Returns(new[] { new TestAgentInfo(agentName, agentType, NET10) });
            provider.IsAgentAvailable(_package).Returns(true);

            // Like the real providers, record which agent was selected.
            provider.GetAgent(_package).Returns(_ =>
            {
                _package.ApplySetting(SettingDefinitions.SelectedAgentName.WithValue(agentName), false);
                return agent;
            });

            return provider;
        }
    }
}
