// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Extensibility;
using NUnit.Framework;

namespace NUnit.Engine.Services
{
    /// <summary>
    /// Runners see extensions through the plain data types in the engine API
    /// (nunit/nunit-console#1980). The engine copies its own extension points and
    /// nodes into them.
    /// </summary>
    public class ExtensionInfoConverterTests
    {
        private const string POINT_PATH = "/NUnit/Engine/Tests/FakePoint";

        private static readonly string[] TwoPropertyNames = { "FileExtension", "Runtime" };
        private static readonly string[] TwoFileExtensions = { ".nunit", ".nunitproj" };
        private static readonly string[] OneRuntime = { "net10.0" };
        private static readonly string[] OnePropertyName = { "FileExtension" };
        private static readonly string[] OneFileExtension = { ".nunit" };

        private ExtensionAssembly _assembly = null!;

        [OneTimeSetUp]
        public void LoadThisAssembly()
        {
            _assembly = new ExtensionAssembly(typeof(ExtensionInfoConverterTests).Assembly.Location, false);
        }

        [OneTimeTearDown]
        public void DisposeAssembly()
        {
            _assembly.Dispose();
        }

        [Test]
        public void NodeIsCopiedToExtensionInfo()
        {
            var node = CreateNode<ExtensionInfoConverterTests>();
            node.Path = POINT_PATH;
            node.Description = "A fake extension";
            node.Enabled = false;
            node.Status = ExtensionStatus.Loaded;

            ExtensionInfo info = ExtensionInfoConverter.ToInfo(node);

            Assert.Multiple(() =>
            {
                Assert.That(info.TypeName, Is.EqualTo(typeof(ExtensionInfoConverterTests).FullName));
                Assert.That(info.Path, Is.EqualTo(POINT_PATH));
                Assert.That(info.Description, Is.EqualTo("A fake extension"));
                Assert.That(info.Enabled, Is.False);
                Assert.That(info.Status, Is.EqualTo(ExtensionInfoStatus.Loaded));
                Assert.That(info.Error, Is.Null);
                Assert.That(info.AssemblyPath, Is.EqualTo(node.AssemblyPath));
                Assert.That(info.AssemblyVersion, Is.EqualTo(node.AssemblyVersion));
                Assert.That(info.AssemblyTargetFramework, Is.EqualTo(node.AssemblyTargetFramework));
                Assert.That(info.Properties, Is.Empty);
            });
        }

        [TestCase(ExtensionStatus.Unloaded, ExtensionInfoStatus.Unloaded)]
        [TestCase(ExtensionStatus.Loaded, ExtensionInfoStatus.Loaded)]
        [TestCase(ExtensionStatus.Error, ExtensionInfoStatus.Error)]
        [TestCase(ExtensionStatus.Unknown, ExtensionInfoStatus.Unknown)]
        public void StatusIsCopied(ExtensionStatus status, ExtensionInfoStatus expected)
        {
            var node = CreateNode<ExtensionInfoConverterTests>();
            node.Status = status;

            Assert.That(ExtensionInfoConverter.ToInfo(node).Status, Is.EqualTo(expected));
        }

        [Test]
        public void EveryExtensionStatusHasAnInfoStatus()
        {
            Assert.That(typeof(ExtensionInfoStatus).GetEnumNames(), Is.EquivalentTo(typeof(ExtensionStatus).GetEnumNames()));
        }

        [Test]
        public void ErrorGivesExceptionTypeAndMessage()
        {
            var node = CreateNode<ExtensionInfoConverterTests>();
            node.Status = ExtensionStatus.Error;
            node.Exception = new InvalidOperationException("Could not create the extension");

            string? error = ExtensionInfoConverter.ToInfo(node).Error;

            Assert.That(error, Is.EqualTo("System.InvalidOperationException: Could not create the extension"));
        }

        [Test]
        public void ErrorGivesOnlyTheReasonAnExtensionWasRejected()
        {
            var node = CreateNode<ExtensionInfoConverterTests>();
            node.Status = ExtensionStatus.Error;
            node.Exception = new ExtensibilityException("Made for an earlier version");

            Assert.That(ExtensionInfoConverter.ToInfo(node).Error, Is.EqualTo("Made for an earlier version"));
        }

        [Test]
        public void ErrorIncludesTheCauseOfAConstructionFailure()
        {
            var node = CreateNode<ExtensionInfoConverterTests>();
            node.Status = ExtensionStatus.Error;
            node.Exception = new ExtensibilityException("Error constructing 'Fake'.", new InvalidOperationException("No license"));

            Assert.That(ExtensionInfoConverter.ToInfo(node).Error,
                Is.EqualTo("Error constructing 'Fake'. System.InvalidOperationException: No license"));
        }

        [Test]
        public void PropertiesAreCopiedWithAllTheirValues()
        {
            var node = CreateNode<ExtensionInfoConverterTests>();
            node.AddProperty("FileExtension", ".nunit");
            node.AddProperty("FileExtension", ".nunitproj");
            node.AddProperty("Runtime", "net10.0");

            var properties = ExtensionInfoConverter.ToInfo(node).Properties;

            Assert.That(properties.Keys, Is.EquivalentTo(TwoPropertyNames));
            Assert.That(properties["FileExtension"], Is.EqualTo(TwoFileExtensions));
            Assert.That(properties["Runtime"], Is.EqualTo(OneRuntime));
        }

        [Test]
        public void ExtensionInfoIsASnapshot()
        {
            var node = CreateNode<ExtensionInfoConverterTests>();
            node.AddProperty("FileExtension", ".nunit");

            ExtensionInfo info = ExtensionInfoConverter.ToInfo(node);
            node.AddProperty("FileExtension", ".added-later");
            node.AddProperty("AddedLater", "value");
            node.Enabled = false;

            Assert.That(info.Properties.Keys, Is.EqualTo(OnePropertyName));
            Assert.That(info.Properties["FileExtension"], Is.EqualTo(OneFileExtension));
            Assert.That(info.Enabled, Is.True);
        }

        [Test]
        public void PointIsCopiedWithItsExtensions()
        {
            var point = new ExtensionPoint(POINT_PATH, typeof(ITestEventListener)) { Description = "A fake extension point" };
            var first = CreateNode<ExtensionInfoConverterTests>();
            var second = CreateNode<ExtensionServiceTests>();
            first.Path = second.Path = POINT_PATH;
            point.Install(first);
            point.Install(second);

            ExtensionPointInfo info = ExtensionInfoConverter.ToInfo(point);

            Assert.Multiple(() =>
            {
                Assert.That(info.Path, Is.EqualTo(POINT_PATH));
                Assert.That(info.Description, Is.EqualTo("A fake extension point"));
                Assert.That(info.TypeName, Is.EqualTo(typeof(ITestEventListener).FullName));
                Assert.That(info.Extensions.Select(e => e.TypeName),
                    Is.EquivalentTo(new[] { typeof(ExtensionInfoConverterTests).FullName, typeof(ExtensionServiceTests).FullName }));
            });
        }

        private ExtensionNode CreateNode<T>()
        {
            var type = _assembly.Assembly.MainModule.GetType(typeof(T).FullName);
            Assert.That(type, Is.Not.Null, $"{typeof(T).FullName} not found in test assembly");
            return new ExtensionNode(_assembly, type);
        }
    }
}
