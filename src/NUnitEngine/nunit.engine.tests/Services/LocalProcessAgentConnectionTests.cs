// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using NSubstitute;
using NUnit.Common;
using NUnit.Framework;

namespace NUnit.Engine.Services
{
    /// <summary>
    /// Tests what happens when an agent process has trouble connecting to the engine.
    /// An idle child process stands in for the agent and the test connects on its behalf.
    /// </summary>
    public class LocalProcessAgentConnectionTests
    {
        private const int TIMEOUT = 10000;

        public enum StrayConnection
        {
            Disconnects,
            SendsNothing,
            SendsUnknownId
        }

        private ServiceContext _services;
        private ConnectionTestAgentProvider _provider;
        private TestPackage _package;

        [SetUp]
        public void SetUp()
        {
            _package = new TestPackage("test-assembly.dll").SubPackages[0];
            _package.AddSetting(SettingDefinitions.TargetFrameworkName.WithValue(".NETCoreApp,Version=v10.0"), false);
            _provider = new ConnectionTestAgentProvider();
            _services = new ServiceContext();
            _services.Add(Substitute.For<ExtensionService>());
            _services.Add(_provider);
            _services.ServiceManager.StartServices();
        }

        [TearDown]
        public void TearDown()
        {
            // Ending the processes also ends any call to GetAgent that's still waiting
            _provider.CleanUp();
            _services.ServiceManager.Dispose();
            _provider.Dispose();
        }

        [Test]
        public void AgentConnects()
        {
            AssertAgentIsAcquired();
        }

        [Test]
        public void AgentConnectsAfterStrayConnection([Values] StrayConnection stray)
        {
            _provider.BeforeAgentConnects = endPoint => _provider.Connect(endPoint, stray);

            AssertAgentIsAcquired();
        }

        [Test]
        public void LaterAgentConnectsAfterStrayConnection([Values] StrayConnection stray)
        {
            AssertAgentIsAcquired();

            _provider.BeforeAgentConnects = endPoint => _provider.Connect(endPoint, stray);
            AssertAgentIsAcquired();

            _provider.BeforeAgentConnects = null;
            AssertAgentIsAcquired();
        }

        [Test]
        public void AgentThatNeverConnectsIsReported()
        {
            _provider.AgentShouldConnect = false;
            _provider.Timeout = 1000;

            var getAgent = Task.Run(() => _provider.GetAgent(_package));

            Assert.That(() => getAgent.Wait(TIMEOUT),
                Throws.InstanceOf<AggregateException>().With.InnerException.InstanceOf<NUnitEngineException>(),
                "GetAgent is still waiting for an agent that never connected");
            Assert.That(getAgent.Exception!.InnerException!.Message, Does.Contain("did not connect"));
            Assert.That(_provider.AgentIsRunning, Is.False, "The agent process is still running");
        }

        private void AssertAgentIsAcquired()
        {
            var getAgent = Task.Run(() => _provider.GetAgent(_package));

            Assert.That(getAgent.Wait(TIMEOUT), Is.True, "GetAgent is still waiting. " + _provider.ConnectionError);
            Assert.That(getAgent.Result.Id, Is.EqualTo(_provider.AgentId));
        }

        private sealed class ConnectionTestAgentProvider : LocalProcessAgentProvider
        {
            private readonly List<Process> _processes = new List<Process>();
            private readonly List<TcpClient> _clients = new List<TcpClient>();

            public bool AgentShouldConnect { get; set; } = true;

            public int Timeout { get; set; } = 120000;

            public Action<IPEndPoint>? BeforeAgentConnects { get; set; }

            public Guid AgentId { get; private set; }

            public bool AgentIsRunning => !_processes[_processes.Count - 1].HasExited;

            public string? ConnectionError { get; private set; }

            internal override int AgentConnectionTimeout => Timeout;

            internal override Process CreateAgentProcess(Guid agentId, string agencyUrl, TestPackage package)
            {
                AgentId = agentId;
                var parts = agencyUrl.Split(':');
                var endPoint = new IPEndPoint(IPAddress.Parse(parts[0]), int.Parse(parts[1]));

                BeforeAgentConnects?.Invoke(endPoint);

                if (AgentShouldConnect)
                    Task.Run(async () =>
                    {
                        // A real agent takes at least this long to start
                        await Task.Delay(1000);
                        try
                        {
                            Connect(endPoint).Client.Send(agentId.ToByteArray());
                        }
                        catch (SocketException ex)
                        {
                            ConnectionError = "The agent could not connect: " + ex.Message;
                        }
                    });

                var process = new Process
                {
                    StartInfo = TestAgentServiceExitTests.CreateStartInfo("--agent-exit-child", 0, false, 60000),
                    EnableRaisingEvents = true
                };
                _processes.Add(process);
                return process;
            }

            public void Connect(IPEndPoint endPoint, StrayConnection stray)
            {
                var client = Connect(endPoint);
                if (stray == StrayConnection.Disconnects)
                    client.Close();
                else if (stray == StrayConnection.SendsUnknownId)
                    client.Client.Send(Guid.NewGuid().ToByteArray());
            }

            private TcpClient Connect(IPEndPoint endPoint)
            {
                var client = new TcpClient();
                lock (_clients)
                    _clients.Add(client);
                client.Connect(endPoint);
                return client;
            }

            public void CleanUp()
            {
                foreach (var process in _processes)
                {
                    if (!process.HasExited)
                        process.Kill();
                    process.WaitForExit(TIMEOUT);
                }

                lock (_clients)
                    foreach (var client in _clients)
                        client.Close();
            }
        }
    }
}
