// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System;
using System.IO;
using System.Runtime.Versioning;

using NSubstitute;
using NUnit.Common;
using NUnit.Engine.Agents;
using NUnit.Framework;

namespace NUnit.Engine.Services
{
    /// <summary>
    /// The engine runs tests in-process by using NUnit.Agent.Core itself. It doesn't
    /// depend on any extension, so the same tests are run with and without an
    /// ExtensionService, which finds the agent packages installed with the tests.
    /// </summary>
    [TestFixture(true)]
    [TestFixture(false)]
    public class InProcessAgentSupportTests
    {
#if NETFRAMEWORK
        private const string TFM = "net462";
        private const string OTHER_FRAMEWORK = ".NETCoreApp,Version=v8.0";
        private static readonly FrameworkName CURRENT_RUNTIME = new FrameworkName(".NETFramework,Version=v4.6.2");
#else
        private const string TFM = "net10.0";
        private const string OTHER_FRAMEWORK = ".NETFramework,Version=v4.6.2";

        // The runtime in use may be later than the one the tests were built for
        private static readonly FrameworkName CURRENT_RUNTIME =
            new FrameworkName(".NETCoreApp", new Version(Environment.Version.Major, Environment.Version.Minor));

        private static readonly string LATER_RUNTIME = $".NETCoreApp,Version=v{Environment.Version.Major + 1}.0";
#endif

        private readonly bool _useExtensions;

        private ServiceContext _services;

        private InProcessAgentProvider _provider => _services.GetService<InProcessAgentProvider>();
        private TestAgentService _agency => _services.GetService<TestAgentService>();

        public InProcessAgentSupportTests(bool useExtensions)
        {
            _useExtensions = useExtensions;
        }

        [SetUp]
        public void SetUp()
        {
            _services = new ServiceContext();
            if (_useExtensions)
                _services.Add(new ExtensionService());
            _services.Add((IService)Substitute.For<ITestRunnerFactory, IService>());
            _services.Add(new InProcessAgentProvider());
            _services.Add(new TestAgentService());
            _services.ServiceManager.StartServices();
        }

        [TearDown]
        public void TearDown()
        {
            _services.ServiceManager.Dispose();
        }

        [Test]
        public void AgentComesFromTheEnginesOwnAgentCore()
        {
            var agent = _agency.GetAgent(CreatePackage(CURRENT_RUNTIME.FullName));

            Assert.That(agent, Is.TypeOf<InProcessTestAgent>());
        }

        [Test]
        public void AssemblyTargetingTheCurrentRuntimeIsAccepted()
        {
            Assert.That(_provider.IsAgentAvailable(CreatePackage(CURRENT_RUNTIME.FullName)), Is.True);
        }

        [Test]
        public void MockAssemblyIsRun()
        {
            var package = CreatePackage(CURRENT_RUNTIME.FullName, Path.GetFullPath($"testdata/{TFM}/mock-assembly.dll"));

            using var runner = _agency.GetAgent(package).CreateRunner(package);
            var result = runner.Run(Substitute.For<ITestEventListener>(), TestFilter.Empty).Xml;

            Assert.That(result.GetAttribute("total"), Is.Not.Null.And.Not.EqualTo("0"), result.OuterXml);
        }

        [Test]
        public void AssemblyForAnotherFrameworkIsRefusedWithTheReason()
        {
            AssertIsRefused(CreatePackage(OTHER_FRAMEWORK), OTHER_FRAMEWORK);
        }

#if !NETFRAMEWORK
        [Test]
        public void AssemblyTargetingALaterRuntimeIsRefusedWithTheReason()
        {
            AssertIsRefused(CreatePackage(LATER_RUNTIME), LATER_RUNTIME);
        }
#endif

        // The engine sets both when an assembly requires X86. A runner may set RunAsX86 alone.
        [TestCase("ImageRequiresX86")]
        [TestCase("RunAsX86")]
        public void X86AssemblyIsRefusedWithTheReasonInA64BitProcess(string settingName)
        {
            var package = CreatePackage(CURRENT_RUNTIME.FullName);
            package.AddSetting(settingName, true, false);

            if (Environment.Is64BitProcess)
                AssertIsRefused(package, "X86");
            else
                Assert.That(_provider.IsAgentAvailable(package), Is.True);
        }

        // Only assemblies built without a TargetFrameworkAttribute have no target framework
        [Test]
        public void AssemblyWithUnknownTargetIsRefusedWithTheReason()
        {
            var package = CreatePackage(CURRENT_RUNTIME.FullName);
            package.RemoveSetting(SettingDefinitions.ImageTargetFrameworkName, false);

            AssertIsRefused(package, "target framework is unknown");
        }

        [TestCase("ImageRequiresX86")]
        [TestCase("RunAsX86")]
        public void X86AssemblyWithUnknownTargetIsRefusedWithTheReasonInA64BitProcess(string settingName)
        {
            var package = CreatePackage(CURRENT_RUNTIME.FullName);
            package.RemoveSetting(SettingDefinitions.ImageTargetFrameworkName, false);
            package.AddSetting(settingName, true, false);

            AssertIsRefused(package, Environment.Is64BitProcess ? "X86" : "target framework is unknown");
        }

        private void AssertIsRefused(TestPackage package, string expectedReason)
        {
            using (Assert.EnterMultipleScope())
            {
                Assert.That(_provider.IsAgentAvailable(package), Is.False);
                Assert.That(() => _agency.GetAgent(package),
                    Throws.InvalidOperationException.With.Message.Contains(expectedReason));
            }
        }

        private static TestPackage CreatePackage(string targetFramework, string path = "dummy.dll")
        {
            var package = new TestPackage(path).SubPackages[0];
            package.AddSetting(SettingDefinitions.ImageTargetFrameworkName.WithValue(targetFramework), false);
            package.AddSetting(SettingDefinitions.TargetFrameworkName.WithValue(targetFramework), false);
            package.AddSetting(SettingDefinitions.RequestedAgentType.WithValue(nameof(TestAgentType.InProcess)), false);
            return package;
        }
    }
}
