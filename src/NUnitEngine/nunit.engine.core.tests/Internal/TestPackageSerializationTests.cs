// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;

namespace NUnit.Engine.Internal
{
    public class TestPackageSerializationTests
    {
        private const string ASSEMBLY_1 = "mock-assembly.dll";
        private const string ASSEMBLY_2 = "notest-assembly.dll";

        private static readonly TestPackage TEST_PACKAGE;
        private static readonly string TEST_PACKAGE_XML;
        private static readonly string TEST_PACKAGE_XML_WITH_XML_DECLARATION;

        static TestPackageSerializationTests() 
        {
            TEST_PACKAGE = new TestPackage(new string[] { ASSEMBLY_1, ASSEMBLY_2 });
            TEST_PACKAGE.AddSetting("foo", "bar");
            TEST_PACKAGE.SubPackages[0].AddSetting("cpu", "x86");

            TEST_PACKAGE_XML =
                $"<TestPackage id=\"{TEST_PACKAGE.ID}\"><Settings foo=\"bar\" />" +
                $"<TestPackage id=\"{TEST_PACKAGE.SubPackages[0].ID}\" fullname=\"{Path.GetFullPath(ASSEMBLY_1)}\"><Settings foo=\"bar\" cpu=\"x86\" /></TestPackage>" +
                $"<TestPackage id=\"{TEST_PACKAGE.SubPackages[1].ID}\" fullname=\"{Path.GetFullPath(ASSEMBLY_2)}\"><Settings foo=\"bar\" /></TestPackage>" +
                "</TestPackage>";

            TEST_PACKAGE_XML_WITH_XML_DECLARATION = "<?xml version = \"1.0\" encoding=\"utf-16\"?>" + TEST_PACKAGE_XML;
        }

        [Test]
        public void TestPackageToXml()
        {
            var xml = TEST_PACKAGE.ToXml();
            Console.WriteLine(xml);
            Assert.That(xml, Is.EqualTo(TEST_PACKAGE_XML));
        }

        [Test]
        public void TestPackageFromXml()
        {
            var package = new TestPackage().FromXml(TEST_PACKAGE_XML);
            Console.WriteLine(package.ToXml());
            ComparePackages(package, TEST_PACKAGE);
        }

        [Test]
        public void TestPackageFromXml_BadRootElementThrowsInvalidOperationException()
        {
            Assert.That(() => new TestPackage().FromXml("<Junk>Not a TestPackage</Junk>"), Throws.InvalidOperationException);
        }

        [Test]
        public void TestPackageFromXml_XmlDeclarationIsIgnored()
        {
            var package = new TestPackage().FromXml(TEST_PACKAGE_XML_WITH_XML_DECLARATION);
            Console.WriteLine(package.ToXml());
            ComparePackages(package, TEST_PACKAGE);
        }

        [Test]
        public void TestPackageRoundTrip()
        {
            var xml = TEST_PACKAGE.ToXml();
            Console.WriteLine(xml);
            Assert.That(xml, Is.EqualTo(TEST_PACKAGE_XML));
            var package = new TestPackage().FromXml(xml);
            ComparePackages(package, TEST_PACKAGE);
        }

        [TestCase(true)]
        [TestCase(false)]
        [TestCase(42)]
        [TestCase(-1)]
        [TestCase("42")]
        [TestCase("True")]
        [TestCase("")]
        [TestCase("<&\"\n;")]
        public void SettingKeepsItsTypeAndValue(object value)
        {
            var package = new TestPackage(ASSEMBLY_1);
            package.AddSetting("setting", value);

            var newPackage = new TestPackage().FromXml(package.ToXml());

            Assert.That(newPackage.Settings["setting"], Is.TypeOf(value.GetType()).And.EqualTo(value));
        }

        [Test]
        public void DictionarySettingIsPreserved()
        {
            var parameters = new Dictionary<string, string> { { "x", "1;2" }, { "a name", "<&\"\n" }, { "empty", "" } };
            var package = new TestPackage(new string[] { ASSEMBLY_1, ASSEMBLY_2 });
            package.AddSetting("before", 1);
            package.AddSetting("parameters", parameters);
            package.AddSetting("none", new Dictionary<string, string>());
            package.AddSetting("after", "text");

            var newPackage = new TestPackage().FromXml(package.ToXml());

            ComparePackages(newPackage, package);
            Assert.That(newPackage.SubPackages[1].Settings["parameters"], Is.InstanceOf<IDictionary<string, string>>());
        }

        private void ComparePackages(TestPackage newPackage, TestPackage oldPackage)
        {
            Assert.Multiple(() =>
            {
                Assert.That(newPackage.Name, Is.EqualTo(oldPackage.Name));
                Assert.That(newPackage.FullName, Is.EqualTo(oldPackage.FullName));
                Assert.That(newPackage.Settings.Count, Is.EqualTo(oldPackage.Settings.Count));
                Assert.That(newPackage.SubPackages.Count, Is.EqualTo(oldPackage.SubPackages.Count));

                foreach (var key in oldPackage.Settings.Keys)
                {
                    Assert.That(newPackage.Settings.ContainsKey(key));
                    Assert.That(newPackage.Settings[key], Is.EqualTo(oldPackage.Settings[key]));
                }

                for (int i = 0; i < oldPackage.SubPackages.Count; i++)
                    ComparePackages(newPackage.SubPackages[i], oldPackage.SubPackages[i]);
            });
        }
    }
}
