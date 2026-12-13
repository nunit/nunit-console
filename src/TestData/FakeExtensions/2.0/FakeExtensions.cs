// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.Versioning;
using System.Xml;
using NUnit.Engine.Extensibility;
using NUnit.Extensibility;

namespace NUnit.Engine.Fakes
{
    [Extension(ExtensibilityVersion = "4.0.0")]
    public class FakeFrameworkDriverExtension : IDriverFactory
    {
#if NETFRAMEWORK
        public IFrameworkDriver GetDriver(AppDomain domain, string id, AssemblyName reference) => throw new NotImplementedException();
#else
        public IFrameworkDriver GetDriver(string id, AssemblyName reference) => throw new NotImplementedException();
#endif

        // Never claim a test assembly, so the real drivers run it.
        public bool IsSupportedTestFramework(AssemblyName reference) => false;
    }

    [Extension(ExtensibilityVersion = "4.0.0")]
    public class FakeProjectLoaderExtension : IProjectLoader
    {
        // Never claim a file, so it doesn't interfere with real projects.
        public bool CanLoadFrom(string path) => false;

        public IProject LoadFrom(string path) => throw new NotImplementedException();
    }

    [Extension(ExtensibilityVersion = "4.0.0")]
    public class FakeResultWriterExtension : IResultWriter
    {
        public void CheckWritability(string outputPath) => throw new NotImplementedException();

        public void WriteResultFile(XmlNode resultNode, TextWriter writer) => throw new NotImplementedException();

        public void WriteResultFile(XmlNode resultNode, string outputPath) => throw new NotImplementedException();
    }

    /// <summary>
    /// Writes a line to the console for each event, abbreviated, so package tests
    /// can tell that a listener extension was installed and called.
    /// </summary>
    [Extension(ExtensibilityVersion = "4.0.0")]
    public class FakeEventListenerExtension : ITestEventListener
    {
        public void OnTestEvent(string report)
        {
            if (report.Length > 63)
                report = report.Substring(0, 60) + "...";
            Console.WriteLine($"EventListener: {report}");
        }
    }

    [Extension(ExtensibilityVersion = "3.4.0")]
    public class Version3Extension : ITestEventListener
    {
        public void OnTestEvent(string report) => throw new NotImplementedException();
    }

    [Extension(ExtensibilityVersion = "4.0.0")]
    public class FakeServiceExtension : IService
    {
        public IServiceLocator ServiceContext
        {
            get
            {
                throw new NotImplementedException();
            }

            set
            {
                throw new NotImplementedException();
            }
        }

        public ServiceStatus Status => throw new NotImplementedException();

        public void StartService() => throw new NotImplementedException();

        public void StopService() => throw new NotImplementedException();
    }

    [Extension(Enabled=false, ExtensibilityVersion = "4.0.0")]
    public class FakeDisabledExtension : ITestEventListener
    {
        public void OnTestEvent(string report) => throw new NotImplementedException();
    }

    [Extension(ExtensibilityVersion = "4.0.0")]
    public class FakeAgentLauncherExtension : IAgentLauncher
    {
        public TestAgentInfo AgentInfo { get; } = new TestAgentInfo(
            typeof(FakeAgentLauncherExtension).FullName, TestAgentType.LocalProcess, new FrameworkName(".NETFramework,Version=v4.6.2"));

        // Never offer to run a package, so the real agents run it.
        public bool CanCreateAgent(TestPackage package) => false;

        public Process CreateAgent(Guid agentId, string agencyUrl, TestPackage package) => throw new NotImplementedException();
    }

    [Extension(ExtensibilityVersion = "4.0.0")]
    public class FakeExtension_NoExtensionPointFound
    {
        public void SomeMethod() => throw new NotImplementedException();
    }
}
