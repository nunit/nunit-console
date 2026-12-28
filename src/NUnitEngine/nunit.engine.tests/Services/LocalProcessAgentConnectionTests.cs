// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using NSubstitute;
using NUnit.Common;
using NUnit.Engine.TestHelpers;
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
        public void AgentCanRegisterBeforeStartReturns()
        {
            _provider.AgentShouldConnect = false;
            _provider.RegisterDuringLaunch = true;

            Assert.That(_provider.GetAgent(_package).Id, Is.EqualTo(_provider.AgentId));
        }

        [Test]
        public void FailedStartRemovesPendingRegistration()
        {
            _provider.AgentShouldConnect = false;
            _provider.FailToStart = true;

            Assert.That(() => _provider.GetAgent(_package), Throws.TypeOf<Win32Exception>());
            Assert.That(_provider._agentProcessIndex, Is.Empty);
            Assert.That(LocalProcessAgentTestAccess.GetStore(_provider).TryGetAgentProcess(_provider.AgentId, out _), Is.False);
            Assert.That(() => _provider.Register(CreateAgent(_provider.AgentId)), Throws.ArgumentException.With.Message.Contains("unknown"));

            _provider.FailToStart = false;
            _provider.AgentShouldConnect = true;
            AssertAgentIsAcquired();
        }

        [Test]
        public void AgentExitingBeforeRegistrationCannotRegisterLater()
        {
            _provider.AgentShouldConnect = false;
            _provider.ExitDuringLaunch = true;

            Assert.That(() => _provider.GetAgent(_package), Throws.TypeOf<NUnitEngineException>().With.Message.Contains("exit code 42"));
            Assert.That(LocalProcessAgentTestAccess.GetStore(_provider).IsAgentActive(_provider.AgentId), Is.False);
            Assert.That(_provider.GetAgentExitMessage(_provider.AgentId), Does.Contain("exit code 42"));
            Assert.That(() => _provider.Register(CreateAgent(_provider.AgentId)), Throws.ArgumentException.With.Message.Contains("Terminated"));
        }

        [Test]
        public void RegisteredAgentExitingDuringLaunchReportsExitOnce()
        {
            _provider.AgentShouldConnect = false;
            _provider.RegisterDuringLaunch = true;
            _provider.ExitDuringLaunch = true;
            int exits = 0;
            _provider.AgentExited += (_, _) => Interlocked.Increment(ref exits);

            Assert.That(() => _provider.GetAgent(_package), Throws.TypeOf<NUnitEngineException>().With.Message.Contains("exit code"));
            Assert.That(SpinWait.SpinUntil(() => Volatile.Read(ref exits) > 0, TIMEOUT), Is.True);
            Assert.That(exits, Is.EqualTo(1));
        }

        private static ITestAgent CreateAgent(Guid id)
        {
            var agent = Substitute.For<ITestAgent>();
            agent.Id.Returns(id);
            return agent;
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
            public bool RegisterDuringLaunch { get; set; }
            public bool ExitDuringLaunch { get; set; }
            public bool FailToStart { get; set; }

            public int Timeout { get; set; } = 120000;

            public Action<IPEndPoint>? BeforeAgentConnects { get; set; }

            public Guid AgentId { get; private set; }

            public bool AgentIsRunning => !_processes[_processes.Count - 1].HasExited;

            public string? ConnectionError { get; private set; }

            internal override int AgentConnectionTimeout => Timeout;

            internal override void StartAgentProcess(Process process)
            {
                base.StartAgentProcess(process);
                if (RegisterDuringLaunch)
                    Register(CreateAgent(AgentId));

                if (ExitDuringLaunch)
                {
                    if (RegisterDuringLaunch)
                        process.Kill();
                    Assert.That(process.WaitForExit(TIMEOUT), Is.True);

                    // Ensure the exit is observed before the launch call returns.
                    // The real Process.Exited callback may also run.
                    OnAgentExit(process);
                    OnAgentExit(process);
                }
            }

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
                    StartInfo = TestAgentServiceExitTests.CreateStartInfo("--agent-exit-child", ExitDuringLaunch ? 42 : 0, false,
                        ExitDuringLaunch && !RegisterDuringLaunch ? 0 : 60000),
                    EnableRaisingEvents = true
                };
                if (FailToStart)
                    process.StartInfo.FileName = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString(), "missing-agent");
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
                    try
                    {
                        if (!process.HasExited)
                            process.Kill();
                        process.WaitForExit(TIMEOUT);
                    }
                    catch (InvalidOperationException)
                    {
                        // A failed launch has no associated native process.
                        process.Dispose();
                    }
                }

                lock (_clients)
                    foreach (var client in _clients)
                        client.Close();
            }
        }
    }
}
