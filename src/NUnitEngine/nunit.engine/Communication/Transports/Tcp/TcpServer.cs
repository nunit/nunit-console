// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using NUnit.Engine.Internal;

namespace NUnit.Engine.Communication.Transports.Tcp
{
    public class TcpServer
    {
        private static readonly Logger log = InternalTrace.GetLogger(typeof(TcpServer));

        private const int GUID_BUFFER_SIZE = 16;

        TcpListener _tcpListener;
        Thread _listenerThread;

        // Clients that haven't identified themselves yet, or null if the server isn't running.
        // Each start uses a new set, so that a client can't be accepted after a restart.
        private HashSet<Socket> _pendingClients;
        private readonly object _pendingLock = new object();

        public delegate void ConnectionEventHandler(Socket clientSocket, Guid id);

        public event ConnectionEventHandler ClientConnected;

        public TcpServer(int port = 0)
        {
            _tcpListener = new TcpListener(IPAddress.Loopback, port);
        }

        /// <summary>
        /// Gets or sets the time in milliseconds a client has to identify itself after connecting.
        /// </summary>
        public int IdTimeout { get; set; } = 30000;

        public IPEndPoint EndPoint => (IPEndPoint)_tcpListener.LocalEndpoint;

        public void Start()
        {
            _tcpListener.Start();

            var pendingClients = new HashSet<Socket>();
            lock (_pendingLock)
                _pendingClients = pendingClients;

            _listenerThread = new Thread(() => WaitForClientConnections(pendingClients))
            {
                Name = "TcpListenerTread",
                IsBackground = true
            };
            _listenerThread.Start();
        }

        public void Stop()
        {
            HashSet<Socket> pendingClients;
            lock (_pendingLock)
            {
                pendingClients = _pendingClients;
                _pendingClients = null;
            }

            try
            {
                _tcpListener.Stop();
            }
            catch (Exception exception)
            {
                log.Error($"Failed to stop listener socket: {exception}");
            }

            // Nothing changes the set once it's no longer the current one
            if (pendingClients != null)
                foreach (var clientSocket in pendingClients)
                    clientSocket.Close();
        }

        private bool IsRunning(HashSet<Socket> pendingClients)
        {
            lock (_pendingLock)
                return _pendingClients == pendingClients;
        }

        private bool AddPendingClient(HashSet<Socket> pendingClients, Socket clientSocket)
        {
            lock (_pendingLock)
                return _pendingClients == pendingClients && pendingClients.Add(clientSocket);
        }

        private bool RemovePendingClient(HashSet<Socket> pendingClients, Socket clientSocket)
        {
            lock (_pendingLock)
                return _pendingClients == pendingClients && pendingClients.Remove(clientSocket);
        }

        private void WaitForClientConnections(HashSet<Socket> pendingClients)
        {
            while (IsRunning(pendingClients))
            {
                try
                {
                    var clientSocket = _tcpListener.AcceptSocket();
                    log.Debug($"Connection from {clientSocket.RemoteEndPoint}");

                    if (!AddPendingClient(pendingClients, clientSocket))
                    {
                        clientSocket.Close();
                        return;
                    }

                    // Use a separate thread, so that a client that doesn't identify itself can't hold up the others
                    var clientThread = new Thread(() => HandleConnection(pendingClients, clientSocket))
                    {
                        Name = "TCPClientThread",
                        IsBackground = true
                    };
                    clientThread.Start();
                }
                catch (Exception exception)
                {
                    // If we were trying to stop, that's all
                    if (!IsRunning(pendingClients))
                        return;

                    // Keep the listener open. Agents that were already started only know the current port.
                    log.Error($"Failed to accept a connection: {exception}");
                    Thread.Sleep(500);
                }
            }
        }

        private void HandleConnection(HashSet<Socket> pendingClients, Socket clientSocket)
        {
            try
            {
                // Upon connection, remote agent must immediately send its Id as identification.
                // Guid is sent as a raw byte array, without any preceding length specified.
                var id = new Guid(ReadBytes(clientSocket, GUID_BUFFER_SIZE, IdTimeout));

                if (!RemovePendingClient(pendingClients, clientSocket))
                    throw new InvalidOperationException("The server has stopped.");

                // From now on, there may be a long wait between messages
                clientSocket.ReceiveTimeout = 0;

                ClientConnected?.Invoke(clientSocket, id);
                log.Debug($"Accepted connection from agent {id:B}");
            }
            catch (Exception exception)
            {
                log.Warning($"Rejected a connection: {exception.Message}");
                RemovePendingClient(pendingClients, clientSocket);
                clientSocket.Close();
            }
        }

        private static byte[] ReadBytes(Socket clientSocket, int numBytes, int timeout)
        {
            var bytes = new byte[numBytes];
            var elapsed = Stopwatch.StartNew();
            int count = 0;
            while (count < numBytes)
            {
                int remaining = timeout - (int)elapsed.ElapsedMilliseconds;
                if (remaining <= 0)
                    throw new TimeoutException("The client did not identify itself in time.");

                clientSocket.ReceiveTimeout = remaining;
                int n = clientSocket.Receive(bytes, count, numBytes - count, SocketFlags.None);
                if (n == 0)
                    throw new InvalidOperationException("The client disconnected without identifying itself.");

                count += n;
            }

            return bytes;
        }
    }
}
