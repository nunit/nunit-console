// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System.Xml;

namespace NUnit.Engine.Tests
{
    using Framework;
    using Internal;

    [TestFixture]
    public class TestEngineResultTests
    {
        private static readonly string xmlText = "<test-assembly result=\"Passed\" total=\"23\" passed=\"23\" failed=\"0\" inconclusive=\"0\" skipped=\"0\" asserts=\"40\" />";

        [Test]
        public void CanCreateFromXmlString()
        {
            TestEngineResult result = new TestEngineResult(xmlText);
            Assert.That(result.IsSingle, Is.True);
            Assert.That(result.Xml.Name, Is.EqualTo("test-assembly"));
            Assert.That(result.Xml.Attributes["result"].Value, Is.EqualTo("Passed"));
            Assert.That(result.Xml.Attributes["total"].Value, Is.EqualTo("23"));
            Assert.That(result.Xml.Attributes["passed"].Value, Is.EqualTo("23"));
            Assert.That(result.Xml.Attributes["failed"].Value, Is.EqualTo("0"));
            Assert.That(result.Xml.Attributes["inconclusive"].Value, Is.EqualTo("0"));
            Assert.That(result.Xml.Attributes["skipped"].Value, Is.EqualTo("0"));
            Assert.That(result.Xml.Attributes["asserts"].Value, Is.EqualTo("40"));
        }

        [Test]
        public void CanCreateFromXmlNode()
        {
            XmlNode node = XmlHelper.CreateTopLevelElement("test-assembly");
            XmlHelper.AddAttribute(node, "result", "Passed");
            XmlHelper.AddAttribute(node, "total", "23");
            XmlHelper.AddAttribute(node, "passed", "23");
            XmlHelper.AddAttribute(node, "failed", "0");
            XmlHelper.AddAttribute(node, "inconclusive", "0");
            XmlHelper.AddAttribute(node, "skipped", "0");
            XmlHelper.AddAttribute(node, "asserts", "40");

            TestEngineResult result = new TestEngineResult(node);
            Assert.That(result.IsSingle, Is.True);
            Assert.That(result.Xml.OuterXml, Is.EqualTo(xmlText));
        }

        [Test]
        public void ResultsAddedAsTextAndAsNodesStayInOrder()
        {
            XmlNode node = XmlHelper.CreateTopLevelElement("second");

            var result = new TestEngineResult("<first />");
            result.Add(node);
            result.Add("<third />");

            Assert.That(result.IsSingle, Is.False);
            Assert.That(result.XmlNodes, Has.Count.EqualTo(3));
            Assert.That(result.XmlNodes[0].Name, Is.EqualTo("first"));
            Assert.That(result.XmlNodes[1], Is.SameAs(node));
            Assert.That(result.XmlNodes[2].Name, Is.EqualTo("third"));
        }

#if NETFRAMEWORK
        [Test]
        public void ResultCreatedFromXmlNodeIsSerialized()
        {
            XmlNode node = XmlHelper.CreateTopLevelElement("second");
            var result = new TestEngineResult("<first />");
            result.Add(node);

            var formatter = new System.Runtime.Serialization.Formatters.Binary.BinaryFormatter();
            using (var stream = new System.IO.MemoryStream())
            {
                formatter.Serialize(stream, result);
                stream.Position = 0;
                var copy = (TestEngineResult)formatter.Deserialize(stream);

                Assert.That(copy.XmlNodes, Has.Count.EqualTo(2));
                Assert.That(copy.XmlNodes[0].OuterXml, Is.EqualTo("<first />"));
                Assert.That(copy.XmlNodes[1].OuterXml, Is.EqualTo("<second />"));
            }
        }
#endif
    }
}
