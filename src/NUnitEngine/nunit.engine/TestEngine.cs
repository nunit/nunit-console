// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using NUnit.Engine.Services;

namespace NUnit.Engine
{
    /// <summary>
    /// The TestEngine provides services that allow a client
    /// program to interact with NUnit in order to explore,
    /// load and run tests.
    /// </summary>
    public class TestEngine : ITestEngine
    {
        #region Public Properties

        public ServiceContext Services { get; } = new ServiceContext();

        public string WorkDirectory { get; set; } = Environment.CurrentDirectory;

        public InternalTraceLevel InternalTraceLevel { get; set; } = InternalTraceLevel.Default;

        private const string NUNIT_EXTENSION_DIRECTORIES = "NUNIT_EXTENSION_DIRECTORIES";

        private readonly ExtensionDirectoryList _extensionDirectories = new ExtensionDirectoryList();

        /// <summary>
        /// Gets the list of additional directories in which to look for extensions.
        /// Add to it before the engine is initialized. Initialization adds the
        /// directories named in NUNIT_EXTENSION_DIRECTORIES at the front, passes the
        /// list to the ExtensionService and makes it read-only.
        /// </summary>
        public IList<string> ExtensionDirectories => _extensionDirectories;

        #endregion

        /// <summary>
        /// Access the public IServiceLocator, first initializing
        /// the services if that has not already been done.
        /// </summary>
        IServiceLocator ITestEngine.Services
        {
            get
            {
                if (!Services.ServiceManager.ServicesInitialized)
                    Initialize();

                return Services;
            }
        }

        /// <summary>
        /// Initialize the engine. This includes initializing mono addins,
        /// setting the trace level and creating the standard set of services
        /// used in the Engine.
        ///
        /// This interface is not normally called by user code. Programs linking
        /// only to the nunit.engine.api assembly are given a
        /// pre-initialized instance of TestEngine. Programs
        /// that link directly to nunit.engine usually do so
        /// in order to perform custom initialization.
        /// </summary>
        public void Initialize()
        {
            // Initialize only once. Later calls, including the one made when the
            // Services property is first used, do nothing.
            if (Services.ServiceManager.ServicesInitialized)
            {
                // A host that started the services itself can't hand over directories afterwards.
                if (!_extensionDirectories.IsFrozen && _extensionDirectories.Count > 0)
                    throw new InvalidOperationException(
                        "ExtensionDirectories were given, but the services have already been started, so they can't be searched.");

                _extensionDirectories.Freeze();
                return;
            }

            if (InternalTraceLevel != InternalTraceLevel.Off && !InternalTrace.Initialized)
            {
#if NET6_0_OR_GREATER
                int id = Environment.ProcessId;
#else
                int id = Process.GetCurrentProcess().Id;
#endif
                var logName = string.Format("InternalTrace.{0}.log", id);
                // The host may name a work directory that doesn't exist yet.
                Directory.CreateDirectory(WorkDirectory);
                InternalTrace.Initialize(Path.Combine(WorkDirectory, logName), InternalTraceLevel);
            }

            // If caller added services beforehand, we don't add any
            if (Services.ServiceCount == 0)
            {
                // Services that depend on other services must be added after their dependencies
                // For example, ResultService uses ExtensionService, so ExtensionService is added
                // before ResultService.
                Services.Add(new TestFilterService());
                Services.Add(new ExtensionService());
                Services.Add(new ProjectService());
                Services.Add(new RuntimeFrameworkService());
                Services.Add(new LocalProcessAgentProvider());
                // Removed temporarily as part of issue 1986
                // Will re-instate in 4.1 release.
                //Services.Add(new RemoteProcessAgentProvider());
                Services.Add(new InProcessAgentProvider());
                Services.Add(new TestAgentService());
                Services.Add(new ResultService());
                Services.Add(new TestRunnerFactory());
            }

            PassExtensionDirectoriesToExtensionService();

            Services.ServiceManager.StartServices();
        }

        // The ExtensionService finds and installs all extensions when it starts, so it
        // must have the complete list of directories before any service is started.
        private void PassExtensionDirectoriesToExtensionService()
        {
            // Environment entries go first, the order the console has always used.
            var fromEnvironment = Environment.GetEnvironmentVariable(NUNIT_EXTENSION_DIRECTORIES);
            if (!string.IsNullOrEmpty(fromEnvironment))
            {
                var entries = fromEnvironment.Split(new[] { Path.PathSeparator }, StringSplitOptions.RemoveEmptyEntries);
                for (int i = 0; i < entries.Length; i++)
                    _extensionDirectories.Insert(i, entries[i]);
            }

            _extensionDirectories.Freeze();

            if (Services.TryGetService<ExtensionService>(out var extensionService))
            {
                if (extensionService.Status != ServiceStatus.Stopped)
                {
                    if (_extensionDirectories.Count > 0)
                        throw new InvalidOperationException(
                            "ExtensionDirectories were given, but the ExtensionService has already been started, so they can't be searched.");
                }
                else
                {
                    extensionService.SetExtensionDirectories(_extensionDirectories);
                }
            }
        }

        // A list of directories that can be changed only until the engine is initialized.
        private sealed class ExtensionDirectoryList : Collection<string>
        {
            private bool _frozen;

            public bool IsFrozen => _frozen;

            public void Freeze() => _frozen = true;

            protected override void InsertItem(int index, string item)
            {
                CheckNotFrozen();
                base.InsertItem(index, item);
            }

            protected override void SetItem(int index, string item)
            {
                CheckNotFrozen();
                base.SetItem(index, item);
            }

            protected override void RemoveItem(int index)
            {
                CheckNotFrozen();
                base.RemoveItem(index);
            }

            protected override void ClearItems()
            {
                CheckNotFrozen();
                base.ClearItems();
            }

            private void CheckNotFrozen()
            {
                if (_frozen)
                    throw new InvalidOperationException("ExtensionDirectories must be set before the engine is initialized.");
            }
        }

        /// <summary>
        /// Returns a test runner for use by clients that need to load the
        /// tests once and run them multiple times. If necessary, the
        /// services are initialized first.
        /// </summary>
        /// <returns>An ITestRunner.</returns>
        public ITestRunner GetRunner(TestPackage package)
        {
            if (!Services.ServiceManager.ServicesInitialized)
                Initialize();

            return new Runners.MasterTestRunner(Services, package);
        }

        #region IDisposable Members

        private bool _disposed = false;

        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
            Services.ServiceManager.StopServices();
        }

        protected virtual void Dispose(bool disposing)
        {
            if (!_disposed)
            {
                if (disposing)
                    Services.ServiceManager.Dispose();

                _disposed = true;
            }
        }

        #endregion
    }
}
