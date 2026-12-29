// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System;
using System.Net;
using System.Net.Sockets;
using NSubstitute;
using NUnit.Engine.Agents;
using NUnit.Engine.Communication.Messages;
using NUnit.Engine.Communication.Protocols;
using NUnit.Engine.Internal;
using NUnit.Framework;

namespace NUnit.Engine.Communication.Transports.Tcp
{
    public class TestAgentTcpTransportTests
    {
        [Test]
        public void ResultOverTheLimitIsReportedAsAnError()
        {
            var runner = Substitute.For<ITestEngineRunner>();
            runner.Load().Returns(new TestEngineResult($"<result>{new string('x', 100000)}</result>"));

            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                var agent = new FakeAgent(runner);
                var transport = new TestAgentTcpTransport(agent, listener.LocalEndpoint.ToString()) { MaxMessageLength = 50000 };
                agent.Transport = transport;
                transport.Start();

                using (var engine = listener.AcceptSocket())
                {
                    engine.ReceiveTimeout = 5000;
                    engine.Receive(new byte[16]); // The agent's id

                    var protocol = new BinarySerializationProtocol();
                    var reader = new SocketReader(engine, protocol);

                    engine.Send(protocol.Encode(new TestEngineMessage(MessageCode.CreateRunner, new TestPackage("test.dll").ToXml())));
                    Assert.That(reader.GetNextMessage().Code, Is.EqualTo(MessageCode.CommandResult));

                    engine.Send(protocol.Encode(new TestEngineMessage(MessageCode.LoadCommand, null)));
                    var reply = reader.GetNextMessage();
                    Assert.That(reply.Code, Is.EqualTo(MessageCode.CommandError));
                    Assert.That(reply.Data, Does.Contain("too big"));
                }
            }
            finally
            {
                listener.Stop();
            }
        }

        private class FakeAgent : RemoteTestAgent
        {
            private readonly ITestEngineRunner _runner;

            public FakeAgent(ITestEngineRunner runner) : base(null, Guid.NewGuid())
            {
                _runner = runner;
            }

            public override ITestEngineRunner CreateRunner(TestPackage package) => _runner;
        }
    }
}
