// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;

namespace NUnit.Engine.Communication.Transports.Tcp
{
    public class TcpServerTests
    {
        private const int TIMEOUT = 5000;

        private static readonly Guid RejectedId = Guid.NewGuid();

        private TcpServer _server;
        private IPEndPoint _endPoint;
        private BlockingCollection<Guid> _acceptedIds;
        private Socket? _acceptedSocket;
        private List<TcpClient> _clients;

        [SetUp]
        public void StartServer()
        {
            _acceptedIds = new BlockingCollection<Guid>();
            _clients = new List<TcpClient>();
            _server = new TcpServer();
            _server.ClientConnected += (socket, id) =>
            {
                // The agency throws when it's given an id it doesn't know
                if (id == RejectedId)
                    throw new ArgumentException("Unknown agent");

                _acceptedSocket = socket;
                _acceptedIds.Add(id);
            };

            _server.Start();
            _endPoint = _server.EndPoint;
        }

        [TearDown]
        public void StopServer()
        {
            _server.Stop();
            foreach (var client in _clients)
                client.Close();

            _acceptedIds.Dispose();
        }

        [TestCase(1)]
        [TestCase(3)]
        [TestCase(20)]
        public void ClientsAreAccepted(int numClients)
        {
            var ids = Enumerable.Range(0, numClients).Select(_ => Guid.NewGuid()).ToArray();
            var clients = ids.Select(_ => CreateClient()).ToArray();

            Parallel.For(0, numClients, i =>
            {
                clients[i].Connect(_endPoint);
                clients[i].Client.Send(ids[i].ToByteArray());
            });

            var accepted = new List<Guid>();
            while (accepted.Count < numClients && _acceptedIds.TryTake(out var id, TIMEOUT))
                accepted.Add(id);

            Assert.That(accepted, Is.EquivalentTo(ids));
        }

        [Test]
        public void IdMayArriveInSeveralParts()
        {
            var id = Guid.NewGuid();
            var bytes = id.ToByteArray();
            var client = Connect();
            client.NoDelay = true;

            client.Client.Send(bytes, 0, 5, SocketFlags.None);
            Thread.Sleep(100);
            client.Client.Send(bytes, 5, 11, SocketFlags.None);

            AssertAccepted(id);
        }

        [TestCase(0)]
        [TestCase(5)]
        public void ClientMayDisconnectWithoutSendingItsId(int bytesSent)
        {
            var client = Connect();
            if (bytesSent > 0)
                client.Client.Send(new byte[bytesSent]);
            client.Close();

            AssertNextClientIsAccepted();
        }

        [Test]
        public void ClientMayStayConnectedWithoutSendingItsId()
        {
            Connect();

            AssertNextClientIsAccepted();
        }

        [Test]
        public void ClientMayBeRejected()
        {
            Connect().Client.Send(RejectedId.ToByteArray());

            // Allow the rejection to take effect
            Thread.Sleep(1000);

            // Agents that were already started only know the original end point
            Assert.That(_server.EndPoint, Is.EqualTo(_endPoint), "The server moved to another port");
            AssertNextClientIsAccepted();
        }

        [Test]
        public void ClientIsDisconnectedIfItDoesNotSendItsIdInTime()
        {
            _server.IdTimeout = 500;
            var client = Connect();
            client.ReceiveTimeout = TIMEOUT;

            Assert.That(client.Client.Receive(new byte[1]), Is.EqualTo(0), "Expected the server to disconnect");
        }

        [Test]
        public void AcceptedClientMayBeIdle()
        {
            _server.IdTimeout = 500;
            AssertNextClientIsAccepted();

            Assert.That(_acceptedSocket!.ReceiveTimeout, Is.EqualTo(0), "The time limit should only apply to the id");
        }

        [TestCase(0)]
        [TestCase(5)]
        public void StoppingDisconnectsClientsThatHaveNotSentTheirId(int bytesSent)
        {
            var client = ConnectWithPartialId(bytesSent);

            _server.Stop();

            Assert.That(IsDisconnected(client), "The client is still connected");
            Assert.That(_acceptedIds, Is.Empty);
        }

        [Test]
        public void StoppingDoesNotDisconnectAcceptedClients()
        {
            var id = Guid.NewGuid();
            var client = Connect();
            client.Client.Send(id.ToByteArray());
            AssertAccepted(id);

            _server.Stop();

            _acceptedSocket!.Send(new byte[] { 42 });
            client.ReceiveTimeout = TIMEOUT;
            var buffer = new byte[1];
            Assert.That(client.Client.Receive(buffer), Is.EqualTo(1));
            Assert.That(buffer[0], Is.EqualTo(42));
        }

        [Test]
        public void ClientFromBeforeARestartIsNotAccepted()
        {
            var client = ConnectWithPartialId(5);

            _server.Stop();
            _server.Start();
            _endPoint = _server.EndPoint;

            try
            {
                client.Client.Send(new byte[11]);
            }
            catch (SocketException)
            {
                // Expected if the client already knows it's disconnected
            }

            Assert.That(_acceptedIds.TryTake(out _, 1000), Is.False, "The old client was accepted");
            AssertNextClientIsAccepted();
        }

        private TcpClient ConnectWithPartialId(int bytesSent)
        {
            var client = Connect();
            if (bytesSent > 0)
                client.Client.Send(new byte[bytesSent]);

            // Clients are taken in order, so the server has the first one once it accepts the next
            AssertNextClientIsAccepted();

            return client;
        }

        private static bool IsDisconnected(TcpClient client)
        {
            client.ReceiveTimeout = TIMEOUT;

            try
            {
                return client.Client.Receive(new byte[1]) == 0;
            }
            catch (SocketException ex)
            {
                return ex.SocketErrorCode == SocketError.ConnectionReset;
            }
        }

        private void AssertNextClientIsAccepted()
        {
            var id = Guid.NewGuid();
            Connect().Client.Send(id.ToByteArray());
            AssertAccepted(id);
        }

        private void AssertAccepted(Guid expected)
        {
            Assert.That(_acceptedIds.TryTake(out var id, TIMEOUT), Is.True, "The client was not accepted");
            Assert.That(id, Is.EqualTo(expected));
        }

        private TcpClient Connect()
        {
            var client = CreateClient();
            client.Connect(_endPoint);
            return client;
        }

        private TcpClient CreateClient()
        {
            var client = new TcpClient();
            _clients.Add(client);
            return client;
        }
    }
}
