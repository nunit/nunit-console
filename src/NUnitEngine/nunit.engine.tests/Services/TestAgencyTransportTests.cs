// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

#if NETFRAMEWORK
using System.IO;
using System.Runtime.Remoting.Channels;
using NUnit.Engine.Communication.Transports.Tcp;
using NUnit.Engine.Services.Tests.Fakes;
using NUnit.Framework;

namespace NUnit.Engine.Services
{
    /// <summary>
    /// Tests that the agency and its agents communicate only by TCP. Remoting is not
    /// secure, because it allows other users of the machine to run code in our processes.
    /// </summary>
    public class TestAgencyTransportTests
    {
        private ServiceContext _services;
        private TestAgency _agency;
        private IChannel[] _channelsBeforeStart;

        [SetUp]
        public void SetUp()
        {
            _channelsBeforeStart = ChannelServices.RegisteredChannels;
            _agency = new TestAgency();
            _services = new ServiceContext();
            _services.Add(new FakeRuntimeService());
            _services.Add(_agency);
            _services.ServiceManager.StartServices();
        }

        [TearDown]
        public void TearDown()
        {
            _services.ServiceManager.Dispose();
        }

        [Test]
        public void AgencyDoesNotOpenARemotingChannel()
        {
            Assert.That(ChannelServices.RegisteredChannels, Is.EqualTo(_channelsBeforeStart));
        }

        [Test]
        [Platform("Win")]
        public void NetFrameworkAgentUsesTcp([Values] bool x86)
        {
            var package = new TestPackage(Path.Combine(TestContext.CurrentContext.TestDirectory, "mock-assembly.dll"));
            package.AddSetting(EnginePackageSettings.TargetRuntimeFramework, "net-4.6.2");
            package.AddSetting(EnginePackageSettings.RunAsX86, x86);

            var agent = _agency.GetAgent(package);
            try
            {
                Assert.That(agent, Is.TypeOf<TestAgentTcpProxy>());
                Assert.That(ChannelServices.RegisteredChannels, Is.EqualTo(_channelsBeforeStart));

                // Show that the agent is able to receive a package and reply
                Assert.That(agent.CreateRunner(package), Is.Not.Null);
            }
            finally
            {
                agent.Stop();
            }

            Assert.That(() => _agency.IsAgentProcessActive(agent.Id, out _), Is.False.After(10000, 100), "The agent did not stop");
        }
    }
}
#endif
