// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

#if NETFRAMEWORK
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using NUnit.Engine.Services.Tests.Fakes;
using NUnit.Framework;

namespace NUnit.Engine.Services
{
    /// <summary>
    /// Tests what happens when an agent process has trouble connecting to the engine.
    /// An idle process stands in for the agent and the test connects on its behalf.
    /// </summary>
    public class TestAgencyConnectionTests
    {
        private const int TIMEOUT = 10000;

        public enum StrayConnection
        {
            Disconnects,
            SendsNothing,
            SendsUnknownId
        }

        private ServiceContext _services;
        private ConnectionTestAgency _agency;
        private TestPackage _package;

        [SetUp]
        public void SetUp()
        {
            _package = new TestPackage("test-assembly.dll");
            _package.Settings[EnginePackageSettings.TargetRuntimeFramework] = "netcore-8.0";
            _agency = new ConnectionTestAgency();
            _services = new ServiceContext();
            _services.Add(new FakeRuntimeService());
            _services.Add(_agency);
            _services.ServiceManager.StartServices();
        }

        [TearDown]
        public void TearDown()
        {
            // Ending the processes also ends any call to GetAgent that's still waiting
            _agency.CleanUp();
            _services.ServiceManager.Dispose();
        }

        [Test]
        public void AgentConnects()
        {
            AssertAgentIsAcquired();
        }

        [Test]
        public void AgentConnectsAfterStrayConnection([Values] StrayConnection stray)
        {
            _agency.BeforeAgentConnects = endPoint => _agency.Connect(endPoint, stray);

            AssertAgentIsAcquired();
        }

        [Test]
        public void LaterAgentConnectsAfterStrayConnection([Values] StrayConnection stray)
        {
            AssertAgentIsAcquired();

            _agency.BeforeAgentConnects = endPoint => _agency.Connect(endPoint, stray);
            AssertAgentIsAcquired();

            _agency.BeforeAgentConnects = null;
            AssertAgentIsAcquired();
        }

        [Test]
        public void AgentThatNeverConnectsIsReported()
        {
            _agency.AgentShouldConnect = false;
            _agency.Timeout = 1000;

            var getAgent = Task.Run(() => _agency.GetAgent(_package));

            Assert.That(() => getAgent.Wait(TIMEOUT),
                Throws.InstanceOf<AggregateException>().With.InnerException.InstanceOf<NUnitEngineException>(),
                "GetAgent is still waiting for an agent that never connected");
            Assert.That(getAgent.Exception.InnerException.Message, Does.Contain("did not connect"));
            Assert.That(_agency.AgentIsRunning, Is.False, "The agent process is still running");
        }

        private void AssertAgentIsAcquired()
        {
            var getAgent = Task.Run(() => _agency.GetAgent(_package));

            Assert.That(getAgent.Wait(TIMEOUT), Is.True, "GetAgent is still waiting. " + _agency.ConnectionError);
            Assert.That(getAgent.Result, Is.Not.Null);
            Assert.That(getAgent.Result.Id, Is.EqualTo(_agency.AgentId));
        }

        private sealed class ConnectionTestAgency : TestAgency
        {
            private readonly List<Process> _processes = new List<Process>();
            private readonly List<TcpClient> _clients = new List<TcpClient>();

            public bool AgentShouldConnect { get; set; } = true;

            public int Timeout { get; set; } = 120000;

            public Action<IPEndPoint> BeforeAgentConnects { get; set; }

            public Guid AgentId { get; private set; }

            public bool AgentIsRunning => !_processes[_processes.Count - 1].HasExited;

            public string ConnectionError { get; private set; }

            internal override int AgentConnectionTimeout => Timeout;

            internal override Process CreateAgentProcess(TestPackage package, Guid agentId)
            {
                AgentId = agentId;
                var parts = TcpEndPoint.Split(':');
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

                // This waits for input without using the processor, and ends normally when the input is closed.
                // The agency throws in an event handler if an agent process ends with an error.
                var process = new Process
                {
                    StartInfo = new ProcessStartInfo
                    {
                        FileName = Path.DirectorySeparatorChar == '\\' ? Path.Combine(Environment.SystemDirectory, "sort.exe") : "cat",
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardInput = true
                    },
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
                        process.StandardInput.Close();
                    process.WaitForExit(TIMEOUT);
                }

                lock (_clients)
                    foreach (var client in _clients)
                        client.Close();
            }
        }
    }
}
#endif
