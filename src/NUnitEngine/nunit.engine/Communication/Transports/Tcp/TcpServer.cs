// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace NUnit.Engine.Communication.Transports.Tcp
{
    internal class TcpServer
    {
        private static readonly Logger log = InternalTrace.GetLogger(typeof(TcpServer));

        private const int GUID_BUFFER_SIZE = 16;

        private TcpListener _tcpListener;
        private Thread? _listenerThread;
        private volatile bool _running;

        public delegate void ConnectionEventHandler(Socket clientSocket, Guid id);

        public event ConnectionEventHandler? ClientConnected;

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
            _running = true;

            _listenerThread = new Thread(WaitForClientConnections)
            {
                Name = "TCPListenerThread",
                IsBackground = true
            };
            _listenerThread.Start();
        }

        public void Stop()
        {
            try
            {
                _running = false;
                _tcpListener.Stop();
            }
            catch (Exception exception)
            {
                log.Error($"Failed to stop listener socket: {exception}");
            }
        }

        private void WaitForClientConnections()
        {
            while (_running)
            {
                try
                {
                    var clientSocket = _tcpListener.AcceptSocket();
                    log.Debug($"Connection from {clientSocket.RemoteEndPoint}");

                    // Use a separate thread, so that a client that doesn't identify itself can't hold up the others
                    var clientThread = new Thread(() => HandleConnection(clientSocket))
                    {
                        Name = "TCPClientThread",
                        IsBackground = true
                    };
                    clientThread.Start();
                }
                catch (Exception exception)
                {
                    // If we were trying to stop, that's all
                    if (!_running)
                        return;

                    // Keep the listener open. Agents that were already started only know the current port.
                    log.Error($"Failed to accept a connection: {exception}");
                    Thread.Sleep(500);
                }
            }
        }

        private void HandleConnection(Socket clientSocket)
        {
            try
            {
                // Upon connection, remote agent must immediately send its Id as identification.
                // Guid is sent as a raw byte array, without any preceding length specified.
                var id = new Guid(ReadBytes(clientSocket, GUID_BUFFER_SIZE, IdTimeout));

                // From now on, there may be a long wait between messages
                clientSocket.ReceiveTimeout = 0;

                if (!_running)
                    throw new InvalidOperationException("The server has stopped.");

                ClientConnected?.Invoke(clientSocket, id);
                log.Debug($"Accepted connection from agent {id:B}");
            }
            catch (Exception exception)
            {
                log.Warning($"Rejected a connection: {exception.Message}");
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
