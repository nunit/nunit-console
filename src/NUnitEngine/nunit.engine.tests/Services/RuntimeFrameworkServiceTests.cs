// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Common;
using NUnit.Framework;

namespace NUnit.Engine.Services
{
    public class RuntimeFrameworkServiceTests
    {
        private RuntimeFrameworkService? _runtimeService;

        private static Runtime _currentRuntime =
            //Type.GetType("Mono.Runtime", false) is not null
            //    ? Runtime.Mono
#if NETFRAMEWORK
                Runtime.Net;
#else
                Runtime.NetCore;
#endif

        // TODO: We cast IRuntimeFramework to RuntimeFramework in several
        // places here. Ideally, we should deal with the interfaces but
        // they would need to be changed to do that. For now, the casts are
        // used since we may end up eliminating the RuntimeFramework class.
        [SetUp]
        public void CreateServiceContext()
        {
            var services = new ServiceContext();
            _runtimeService = new RuntimeFrameworkService();
            services.Add(_runtimeService);
            services.ServiceManager.StartServices();
        }

        [TearDown]
        public void StopService()
        {
            _runtimeService?.StopService();
            _runtimeService?.Dispose();
        }

        [Test]
        public void ServiceIsStarted()
        {
            Assert.That(_runtimeService?.Status, Is.EqualTo(ServiceStatus.Started));
        }

#if DEBUG
        private const string AGENTS_DIR = "../../../../nunit.engine/bin/Debug/agents/";
#else
        private const string AGENTS_DIR = "../../../../nunit.engine/bin/Release/agents/";
#endif

        [TestCase("net462", false, ".NETFramework,Version=v4.6.2")]
        [TestCase("net462", true, ".NETFramework,Version=v4.6.2")]
        public void SelectRuntimeFramework(string runtime, bool runAsX86, string expectedFrameworkName)
        {
            var assemblyPath = Path.GetFullPath($"testdata/{runtime}/{(runAsX86 ? "mock-assembly-x86.dll" : "mock-assembly.dll")}");

            Assert.That(File.Exists(assemblyPath), $"File does not exist: {assemblyPath}");
            var package = new TestPackage(assemblyPath).SubPackages[0];

            _runtimeService?.SelectRuntimeFramework(package);

            Assert.That(package.Settings.GetValueOrDefault(SettingDefinitions.TargetFrameworkName), Is.EqualTo(expectedFrameworkName));
            Assert.That(package.Settings.GetValueOrDefault(SettingDefinitions.RunAsX86), Is.EqualTo(runAsX86));
        }

        [Test]
        public void RequestedFrameworkTakesPrecedenceOverImageTarget()
        {
            Assume.That(_runtimeService!.IsAvailable("net10.0", false));
            var assemblyPath = Path.GetFullPath("testdata/net8.0/mock-assembly.dll");
            Assert.That(File.Exists(assemblyPath), Is.True);
            var package = new TestPackage(assemblyPath).SubPackages[0];
            package.AddSetting(SettingDefinitions.RequestedRuntimeFramework.WithValue("net10.0"), false);

            _runtimeService.SelectRuntimeFramework(package);

            Assert.That(package.Settings.GetValueOrDefault(SettingDefinitions.RequestedFrameworkName), Is.EqualTo(".NETCoreApp,Version=v10.0"));
            Assert.That(package.Settings.GetValueOrDefault(SettingDefinitions.TargetFrameworkName), Is.EqualTo(".NETCoreApp,Version=v10.0"));
            Assert.That(package.Settings.GetValueOrDefault(SettingDefinitions.ImageTargetFrameworkName), Is.EqualTo(".NETCoreApp,Version=v8.0"));
        }

        [Test]
        public void CanGetCurrentFramework()
        {
            var framework = _runtimeService?.CurrentFramework as RuntimeFramework;
            Assert.That(framework, Is.Not.Null);
            Assert.That(framework!.FrameworkName.Identifier, Is.EqualTo(_currentRuntime.FrameworkIdentifier));
        }

        /// <summary>
        /// Verifies the compatibility profile reported by a real Mono host.
        /// The existing availability tests also require that profile to be registered.
        /// </summary>
        [Test]
        public void MonoUsesFrameworkCompatibilityProfile()
        {
            if (Type.GetType("Mono.Runtime", false) is null)
                Assert.Ignore("Requires an actual Mono host.");

            var framework = _runtimeService!.CurrentFramework;
            Assert.That(framework.FrameworkName.Identifier, Is.EqualTo(FrameworkIdentifiers.NetFramework));
            Assert.That(framework.FrameworkName.Version.Major, Is.EqualTo(Environment.Version.Major));
            Assert.That(framework.FrameworkName.Version, Is.EqualTo(new Version(4, 5)));
        }

        [Test]
        public void AvailableFrameworks()
        {
            var available = _runtimeService?.AvailableRuntimes;
            Assert.That(available?.Count, Is.GreaterThan(0));
            foreach (var framework in available!)
                Console.WriteLine("Available: {0}", framework.DisplayName);
        }

        [Test]
        public void CurrentFrameworkMustBeAvailable()
        {
            // TODO: Eliminate the cast once the interface is updated to include the TFM property
            var current = _runtimeService?.CurrentFramework as RuntimeFramework;
            Assert.That(current, Is.Not.Null);
            Console.WriteLine("Current framework is {0} ({1})", current!.DisplayName, current.TFM);
            Assert.That(_runtimeService!.IsAvailable(current.TFM, false), "{current} not available");
        }

        [Test]
        public void AvailableFrameworksList_IncludesCurrentFramework()
        {
            var current = _runtimeService?.CurrentFramework as RuntimeFramework;
            Assert.That(current, Is.Not.Null);

            foreach (var framework in _runtimeService!.AvailableRuntimes)
            {
                RuntimeFramework? runtimeFramework = framework as RuntimeFramework;
                Assert.That(runtimeFramework, Is.Not.Null);
                if (current!.Supports(runtimeFramework!))
                    return;
            }

            Assert.Fail("CurrentFramework not listed as available");
        }

        [Test]
        public void AvailableFrameworksList_ContainsNoDuplicates()
        {
            var names = new List<string>();
            foreach (var framework in _runtimeService!.AvailableRuntimes)
                names.Add(framework.DisplayName);
            Assert.That(names, Is.Unique);
        }

        //[TestCase("mono", 2, 0, "net-4.0")]
        //[TestCase("net", 2, 0, "net-4.0")]
        //[TestCase("net", 3, 5, "net-4.0")]

        public void EngineOptionPreferredOverImageTarget(string framework, int majorVersion, int minorVersion, string requested)
        {
            var package = new TestPackage("test");
            package.AddSetting(SettingDefinitions.ImageTargetFrameworkName.WithValue(framework), true);
            package.AddSetting(SettingDefinitions.ImageRuntimeVersion.WithValue($"{majorVersion}.{minorVersion}"), true);
            package.AddSetting(SettingDefinitions.RequestedRuntimeFramework.WithValue(requested), true);

            _runtimeService!.SelectRuntimeFramework(package);
            Assert.That(package.Settings.GetValueOrDefault(SettingDefinitions.RequestedRuntimeFramework), Is.EqualTo(requested));
        }

        //[Test]
        public void RuntimeFrameworkIsSetForSubpackages()
        {
            //Runtime Service verifies that requested frameworks are available, therefore this test can only currently be run on platforms with both CLR v2 and v4 available
            Assume.That(_runtimeService!.IsAvailable("net20", false));
            Assume.That(_runtimeService!.IsAvailable("net20", true));
            Assume.That(_runtimeService!.IsAvailable("net40", false));
            Assume.That(_runtimeService!.IsAvailable("net40", true));

            var topLevelPackage = new TestPackage(["a.dll", "b.dll"]);

            var net20Package = topLevelPackage.SubPackages[0];
            net20Package.AddSetting(SettingDefinitions.ImageRuntimeVersion.WithValue("2.0"), false);
            var net40Package = topLevelPackage.SubPackages[1];
            net40Package.AddSetting(SettingDefinitions.ImageRuntimeVersion.WithValue("4.0"), false);

            _runtimeService.SelectRuntimeFramework(topLevelPackage);

            Assert.Multiple(() =>
            {
#pragma warning disable 612, 618
                var NF = FrameworkIdentifiers.NetFramework;
                Assert.That(
                    net20Package.Settings.GetValueOrDefault(SettingDefinitions.TargetFrameworkName),
                    Is.EqualTo($"{NF},Version=v2.0"));
                Assert.That(
                    net40Package.Settings.GetValueOrDefault(SettingDefinitions.TargetFrameworkName),
                    Is.EqualTo($"{NF},Version=v4.0"));
#pragma warning restore 612, 618
            });
        }
    }
}
