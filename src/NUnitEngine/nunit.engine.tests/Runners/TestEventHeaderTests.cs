// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System.Xml;
using NUnit.Framework;

namespace NUnit.Engine.Runners.Tests
{
    public class TestEventHeaderTests
    {
        [TestCase("<start-test id=\"0-1\" parentId=\"0-2\" name=\"T\" />", "start-test", "0-1")]
        [TestCase("<start-test parentId=\"0-2\" id=\"0-1\" />", "start-test", "0-1")]
        [TestCase("<test-case id='0-1'><properties id='9' /></test-case>", "test-case", "0-1")]
        [TestCase("<test-suite type=\"id='7' > /\" id = '0-1'>\r\n</test-suite>", "test-suite", "0-1")]
        [TestCase("  \r\n<test-case\r\n\tid=\"0-1\"/>", "test-case", "0-1")]
        [TestCase("<test-case id=\"\"/>", "test-case", "")]
        [TestCase("<test-case id=\"a&amp;b\"/>", "test-case", "a&b")]
        [TestCase("<?xml version=\"1.0\"?><test-case id=\"0-1\"/>", "test-case", "0-1")]
        [TestCase("<!-- c --><test-case id=\"0-1\"/>", "test-case", "0-1")]
        [TestCase("<test-output testid=\"0-1\"><![CDATA[ id=\"3\" ]]></test-output>", "test-output", null)]
        [TestCase("<start-run/>", "start-run", null)]
        [TestCase("<start-run>text id=\"3\"</start-run>", "start-run", null)]
        public void ReadsNameAndId(string report, string expectedName, string expectedId)
        {
            TestEventHeader.Read(report, out string name, out string id);

            Assert.That(name, Is.EqualTo(expectedName));
            Assert.That(id, Is.EqualTo(expectedId));
        }

        [TestCase("")]
        [TestCase("text")]
        [TestCase("<")]
        [TestCase("<test-case")]
        [TestCase("<test-case id")]
        [TestCase("<test-case id=0-1/>")]
        [TestCase("<test-case id=\"0-1")]
        public void ThrowsWhenThereIsNoStartTag(string report)
        {
            Assert.That(() => TestEventHeader.Read(report, out _, out _), Throws.InstanceOf<XmlException>());
        }
    }
}
