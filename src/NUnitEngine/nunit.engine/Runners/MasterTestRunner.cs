// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime;
using System.Text;
using System.Threading;
using System.Timers;
using System.Xml;
using NUnit.Common;
using NUnit.Engine.Services;
using TestCentric.Metadata;
using Timer = System.Timers.Timer;

namespace NUnit.Engine.Runners
{
    /// <summary>
    /// MasterTestRunner implements the ITestRunner interface, which
    /// is the user-facing representation of a test runner. It uses
    /// various internal runners to load and run tests for the user.
    /// </summary>
    internal class MasterTestRunner : ITestRunner
    {
        // MasterTestRunner is the only runner that is passed back
        // to users asking for an ITestRunner. The actual details of
        // execution are handled by various internal runners, which
        // implement ITestEngineRunner.
        //
        // Explore and execution results from MasterTestRunner are
        // returned as XmlNodes, created from the internal
        // TestEngineResult representation.
        //
        // MasterTestRunner is responsible for creating the test-run
        // element, which wraps all the individual assembly and project
        // results.
        //
        // Transient engine runners are disposed when each operation ends,
        // releasing their agents and assemblies (issue 1425). Modern
        // in-process runners must keep their loaded tests between operations
        // to preserve the test IDs returned to the caller (issue 2061).

        private static readonly Logger log = InternalTrace.GetLogger(typeof(MasterTestRunner));

        private ITestEngineRunner? _engineRunner;
        private readonly IServiceLocator _services;
        private readonly ExtensionService _extensionService;
        private readonly IRuntimeFrameworkService _runtimeService;
        private readonly IProjectService _projectService;
        private ITestRunnerFactory _testRunnerFactory;
        private bool _disposed;
        private TestEngineResult? _exploreResult;
        private string? _exploreFilter;

        private TestEventDispatcher _eventDispatcher = new TestEventDispatcher();
        private WorkItemTracker _workItemTracker = new WorkItemTracker();

        private int _testRunTimeout;

        private const int WAIT_FOR_CANCEL_TO_COMPLETE = 5000;

        // How long a run timeout waits for RequestStop to work before
        // calling ForcedStop. Settable so tests don't have to wait.
        internal int StopWaitTimeout { get; set; } = WAIT_FOR_CANCEL_TO_COMPLETE;

        public MasterTestRunner(IServiceLocator services, TestPackage package)
        {
            Guard.ArgumentNotNull(services);
            Guard.ArgumentNotNull(package);

            _services = services;

            // Get references to the services we use
            _projectService = _services.GetService<IProjectService>();
            _testRunnerFactory = _services.GetService<ITestRunnerFactory>();
            _runtimeService = _services.GetService<IRuntimeFrameworkService>();
            _extensionService = _services.GetService<ExtensionService>();

            _testRunTimeout = package.Settings.GetValueOrDefault(SettingDefinitions.TestRunTimeout);

            // Some files in the top level package may be projects.
            // Expand them so that they contain subprojects for
            // each contained assembly.
            EnsurePackagesAreExpanded(package);

            // Last chance to catch invalid settings in package,
            // in case the client runner missed them. Currently,
            // there is nothing to check for the .NET 8.0 build.
            ValidatePackageSettings(package);

            // Operations that reload tests use the same seed every time,
            // so that generated test cases keep the same ids.
            EnsureRandomSeeds(package, new Random().Next());

            // Agents find their own extensions, so they need the same directories
            // and the same requests to enable or disable extensions. Only settings with
            // a value are added, so first remove any left by an earlier runner.
            RemoveExtensionSettings(package);
            package.AddExtensionSettings(
                _extensionService.ExtensionDirectories,
                _extensionService.EnabledExtensions,
                _extensionService.DisabledExtensions);

            TestPackage = package;
        }

        private static void RemoveExtensionSettings(TestPackage package)
        {
            package.Settings.Remove(ExtensionSettings.ExtensionDirectories);
            package.Settings.Remove(ExtensionSettings.EnabledExtensions);
            package.Settings.Remove(ExtensionSettings.DisabledExtensions);

            foreach (var subPackage in package.SubPackages)
                RemoveExtensionSettings(subPackage);
        }

        // Gives every package that has no seed the seed of its nearest ancestor
        // that has one, or the default if none does. Seeds already set are kept.
        private static void EnsureRandomSeeds(TestPackage package, int inheritedSeed)
        {
            int seed;
            if (package.Settings.HasSetting(SettingDefinitions.RandomSeed))
            {
                seed = package.Settings.GetValueOrDefault(SettingDefinitions.RandomSeed);
            }
            else
            {
                seed = inheritedSeed;
                package.Settings.Add(SettingDefinitions.RandomSeed.WithValue(seed));
            }

            foreach (var subPackage in package.SubPackages)
                EnsureRandomSeeds(subPackage, seed);
        }

        /// <summary>
        /// The Top-level TestPackage for which this is the runner.
        /// </summary>
        protected TestPackage TestPackage { get; }

        /// <summary>
        /// The result of the last call to LoadPackage
        /// </summary>
        protected TestEngineResult? LoadResult { get; set; }

        /// <summary>
        /// Gets an indicator of whether the package has been loaded.
        /// </summary>
        protected bool IsPackageLoaded
        {
            get { return LoadResult is not null || _exploreResult is not null; }
        }

        // Non-zero while a run is in progress. Set and cleared with
        // Interlocked so two concurrent Run calls can't both start.
        private int _runInProgress;

        // Set when ForcedStop is called during a run, so the run reports
        // items that never finished as cancelled.
        private volatile bool _forcedStopRequested;

        // The run in progress, if any. A run timeout acts only on the run that
        // created it, so starting, ending and timing out a run all take this lock.
        private readonly object _runLock = new object();
        private RunState? _currentRun;

        // What belongs to one run: its timeout timer and its own completion signal,
        // so a later run on the same runner can't be mistaken for it.
        private sealed class RunState
        {
            public ManualResetEventSlim Completed { get; } = new ManualResetEventSlim(false);

            public Timer? Timer { get; set; }
            public RunStopState Stop { get; } = new RunStopState();
            public bool ExecutionStarted { get; set; }
            public bool ExecutionFinished { get; set; }
            public bool TimedOut { get; set; }

            public void StopTimer()
            {
                if (Timer is not null)
                {
                    Timer.Stop();
                    Timer.Dispose();
                    Timer = null;
                }
            }
        }

        /// <summary>
        /// Get a flag indicating whether a test is running
        /// </summary>
        public bool IsTestRunning => Volatile.Read(ref _runInProgress) != 0;

        /// <summary>
        /// Load a TestPackage for possible execution.The
        /// explicit implementation returns an ITestEngineResult
        /// for consumption by clients.
        /// </summary>
        /// <returns>An XmlNode representing the loaded assembly.</returns>
        /// <exception cref="InvalidOperationException">If a test run is in progress</exception>
        public XmlNode Load()
        {
            EnsureNoRunInProgress(nameof(Load));
            UnloadPackage();

            LoadResult = AdjustResultForProjects(UseEngineRunner(r => r.Load())).MakeTestRunResult(TestPackage);

            return LoadResult.Xml;
        }

        /// <summary>
        /// Unload any loaded TestPackage. If none is loaded,
        /// the call is ignored.
        /// </summary>
        /// <exception cref="InvalidOperationException">If a test run is in progress</exception>
        public void Unload()
        {
            EnsureNoRunInProgress(nameof(Unload));

            UnloadPackage();
        }

        /// <summary>
        /// Reload the currently loaded test package.
        /// </summary>
        /// <returns>An XmlNode representing the loaded package</returns>
        /// <exception cref="InvalidOperationException">If no package has been loaded or a test run is in progress</exception>
        public XmlNode Reload()
        {
            EnsureNoRunInProgress(nameof(Reload));
            UnloadPackage();

            LoadResult = AdjustResultForProjects(UseEngineRunner(r => r.Reload())).MakeTestRunResult(TestPackage);

            return LoadResult.Xml;
        }

        /// <summary>
        /// Count the test cases that would be run under the specified
        /// filter, loading the TestPackage if it is not already loaded.
        /// </summary>
        /// <param name="filter">A TestFilter</param>
        /// <returns>The count of test cases.</returns>
        /// <exception cref="InvalidOperationException">If a test run is in progress</exception>
        public int CountTestCases(TestFilter filter)
        {
            EnsureNoRunInProgress(nameof(CountTestCases));

            return UseEngineRunner(r => r.CountTestCases(filter));
        }

        /// <summary>
        /// Run the tests in a loaded TestPackage. The explicit
        /// implementation returns an ITestEngineResult for use
        /// by external clients.
        /// </summary>
        /// <param name="listener">An ITestEventHandler to receive events</param>
        /// <param name="filter">A TestFilter used to select tests</param>
        /// <returns>An XmlNode giving the result of the test execution</returns>
        /// <exception cref="InvalidOperationException">If a test run is already in progress</exception>
        public XmlNode Run(ITestEventListener? listener, TestFilter filter)
        {
            BeginRun();

            return RunTests(listener, filter).Xml;
        }

        /// <summary>
        /// Start a run of the tests in the loaded TestPackage. The tests are run
        /// asynchronously and the listener interface is notified as it progresses.
        /// </summary>
        /// <param name="listener">The listener that is notified as the run progresses</param>
        /// <param name="filter">A TestFilter used to select tests</param>
        /// <exception cref="InvalidOperationException">If a test run is already in progress</exception>
        public ITestRun RunAsync(ITestEventListener? listener, TestFilter filter)
        {
            // Mark the run as started before returning, so that a caller
            // can't slip in another command before the worker starts.
            BeginRun();

            return RunTestsAsync(listener, filter);
        }

        /// <summary>
        /// Cancel the ongoing test run. If no  test is running, the call is ignored.
        /// </summary>
        public void RequestStop()
        {
            ITestEngineRunner? runner;
            lock (_runLock)
                runner = RecordStopRequest();

            // The call can block waiting for the run to finish. Capture the
            // runner and release the lifetime lock. A stopped run never reuses it.
            runner?.RequestStop();
        }

        // Called under _runLock. Record the stop even during pre-count or runner
        // construction, and capture the runner belonging to this run if active.
        private ITestEngineRunner? RecordStopRequest()
        {
            if (_currentRun is null || _currentRun.ExecutionFinished)
                return null;

            _currentRun.Stop.Request();
            return _currentRun.ExecutionStarted ? _engineRunner : null;
        }

        /// <summary>
        /// Force the ongoing test run to stop. Lower-level runners kill agent
        /// processes where they can. When the run returns, any tests or suites
        /// that never reported completion are reported as cancelled. If no test
        /// is running, the call is passed on but has no effect here.
        /// </summary>
        public void ForcedStop()
        {
            lock (_runLock)
                ForcedStopCurrentRun();
        }

        // The caller holds _runLock, so no run can start or end meanwhile.
        private void ForcedStopCurrentRun()
        {
            // Set before the stop, since the run may return as soon as it happens.
            if (_currentRun is null || _currentRun.ExecutionFinished)
                return;

            _forcedStopRequested = true;
            _currentRun.Stop.Request();
            _engineRunner?.ForcedStop();
        }

        /// <summary>
        /// Explore a loaded TestPackage and return information about
        /// the tests found.
        /// </summary>
        /// <param name="filter">A TestFilter used to select tests</param>
        /// <returns>An XmlNode representing the tests found.</returns>
        /// <exception cref="InvalidOperationException">If a test run is in progress</exception>
        public XmlNode Explore(TestFilter filter)
        {
            EnsureNoRunInProgress(nameof(Explore));

            if (_exploreResult is null || _exploreFilter != filter.Text)
            {
                _exploreResult = AdjustResultForProjects(UseEngineRunner(r => r.Explore(filter))).MakeTestRunResult(TestPackage);
                _exploreFilter = filter.Text;
            }

            return _exploreResult.Xml;
        }

        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        /// <summary>
        /// Dispose of this object.
        /// </summary>
        private void Dispose(bool disposing)
        {
            if (!_disposed)
            {
                if (disposing)
                {
                    StopRunTimer();
                    ReleaseEngineRunner();
                }

                _disposed = true;
            }
        }

        // Exposed for testing
        internal ITestEngineRunner GetEngineRunner()
        {
            if (_engineRunner is null)
            {
                var leafPackages = TestPackage.Select(p => !p.HasSubPackages);

                // Analyze each TestPackage, adding settings that describe
                // each contained assembly, including it's target runtime.
                foreach (var assemblyPackage in leafPackages)
                    _runtimeService.SelectRuntimeFramework(assemblyPackage);
#if OLD_NET_CORE_CODE
                var package = leafPackages[0];
                string packageName = package.FullName ?? string.Empty;

                if (File.Exists(packageName))
                try
                {
                    using (var assembly = AssemblyDefinition.ReadAssembly(packageName))
                    {
                        string frameworkName;
                        string targetVersion = assembly.GetRuntimeVersion().ToString(3);
                        if (!assembly.TryGetFrameworkName(out frameworkName))
                            frameworkName = $".NETFramework,Version=v{targetVersion}";

                        bool requiresX86 = assembly.RequiresX86();
                        bool requiresAssemblyResolver = assembly.HasAttribute("NUnit.Framework.TestAssemblyDirectoryResolveAttribute");

                        package.Settings.Set(SettingDefinitions.ImageRuntimeVersion.WithValue(targetVersion));
                        package.Settings.Set(SettingDefinitions.ImageTargetFrameworkName.WithValue(frameworkName));
                        package.Settings.Set(SettingDefinitions.ImageRequiresX86.WithValue(true));
                        package.Settings.Set(SettingDefinitions.RunAsX86.WithValue(true));
                        package.Settings.Set(SettingDefinitions.ImageRequiresDefaultAppDomainAssemblyResolver.WithValue(requiresAssemblyResolver));
                    }
                }
                catch (BadImageFormatException)
                {
                    // "Unmanaged" is not a valid framework identifier but we handle it upstream
                    // using UnmanagedCodeTestRunner, which doesn't actually try to run it.
                    package.Settings.Set(SettingDefinitions.ImageTargetFrameworkName.WithValue("Unmanaged,Version=0.0"));
                }
#endif
                _engineRunner = _testRunnerFactory.MakeTestRunner(TestPackage);
            }

            return _engineRunner;
        }

        // Performs one operation, retaining only runners that need their loaded
        // tests for subsequent operations. Exceptions always release the runner.
        private T UseEngineRunner<T>(Func<ITestEngineRunner, T> operation)
        {
            try
            {
                var result = operation(GetEngineRunner());
                CompleteEngineOperation();
                return result;
            }
            catch
            {
                ReleaseEngineRunner();
                ClearResults();
                throw;
            }
        }

        private void CompleteEngineOperation()
        {
            if (_engineRunner is not TestEngineRunner runner || !runner.CompleteOperation())
                ReleaseEngineRunner();
        }

        // Disposes the engine runner, if any. The next operation creates a new one.
        // An error while unloading is logged, so it doesn't hide the operation's result.
        private void ReleaseEngineRunner()
        {
            ITestEngineRunner? runner;

            // A ForcedStop holds the lock while it uses the runner.
            lock (_runLock)
            {
                runner = _engineRunner;
                _engineRunner = null;
            }

            try
            {
                runner?.Dispose();
            }
            catch (Exception ex)
            {
                log.Error("Error disposing engine runner: {0}", ExceptionHelper.BuildMessageAndStackTrace(ex));
            }
        }

        // The TestEngineResult returned to MasterTestRunner contains no info
        // about projects. At this point, if there are any projects, the result
        // needs to be modified to include info about them. Doing it this way
        // allows the lower-level runners to be completely ignorant of projects
        private TestEngineResult AdjustResultForProjects(TestEngineResult result)
        {
            Guard.ArgumentNotNull(result);

            // See if we have any projects to deal with. At this point,
            // any subpackage, which itself has subpackages, is a project
            // we expanded.
            bool hasProjects = false;
            foreach (var p in TestPackage.SubPackages)
                hasProjects |= p.HasSubPackages;

            // If no Projects, there's nothing to do
            if (!hasProjects)
                return result;

            // If there is just one subpackage, it has to be a project and we don't
            // need to rebuild the XML but only wrap it with a project result.
            if (TestPackage.SubPackages.Count == 1)
                return result.MakeProjectResult(TestPackage.SubPackages[0]);

            // Most complex case - we need to work with the XML in order to
            // examine and rebuild the result to include project nodes.
            // NOTE: The algorithm used here relies on the ordering of nodes in the
            // result matching the ordering of subpackages under the top-level package.
            // If that should change in the future, then we would need to implement
            // identification and summarization of projects into each of the lower-
            // level TestEngineRunners. In that case, we will be warned by failures
            // of some of the MasterTestRunnerTests.

            // Start a fresh TestEngineResult for top level
            var topLevelResult = new TestEngineResult();
            int nextTest = 0;

            foreach (var subPackage in TestPackage.SubPackages)
            {
                if (subPackage.HasSubPackages)
                {
                    // This is a project, create an intermediate result
                    var projectResult = new TestEngineResult();

                    // Now move any children of this project under it. As noted
                    // above, we must rely on ordering here because (1) the
                    // fullname attribute is not reliable on all nunit framework
                    // versions, (2) we may have duplicates of the same assembly
                    // and (3) we have no info about the id of each assembly.
                    int numChildren = subPackage.SubPackages.Count;
                    while (numChildren-- > 0)
                        projectResult.Add(result.XmlNodes[nextTest++]);

                    topLevelResult.Add(projectResult.MakeProjectResult(subPackage).Xml);
                }
                else
                {
                    // Add the next assembly package to our new result
                    topLevelResult.Add(result.XmlNodes[nextTest++]);
                }
            }

            return topLevelResult;
        }

        private void EnsurePackagesAreExpanded(TestPackage package)
        {
            foreach (var subPackage in package.SubPackages)
            {
                EnsurePackagesAreExpanded(subPackage);
            }

            if (package.SubPackages.Count == 0 && IsProjectPackage(package))
            {
                _projectService.ExpandProjectPackage(package);
            }
        }

        private bool IsProjectPackage(TestPackage package)
        {
            Guard.ArgumentNotNull(package);

            return
                _projectService is not null
                && !string.IsNullOrEmpty(package.FullName)
                && _projectService.CanLoadFrom(package.FullName);
        }

        // Any Errors thrown from this method indicate that the client
        // runner is putting invalid values into the package.
        private void ValidatePackageSettings(TestPackage package)
        {
            var sb = new StringBuilder();

            var frameworkSetting = package.Settings.GetValueOrDefault(SettingDefinitions.RequestedRuntimeFramework);
            var runAsX86 = package.Settings.GetValueOrDefault(SettingDefinitions.RunAsX86);

            if (frameworkSetting.Length > 0)
            {
                // Check requested framework is actually available
                if (!_runtimeService.IsAvailable(frameworkSetting, runAsX86))
                    sb.Append($"\n* The requested framework {frameworkSetting} is unknown or not available.\n");
            }

            if (sb.Length > 0)
                throw new NUnitEngineException($"The following errors were detected in the TestPackage:\n{sb}");
        }

        /// <summary>
        /// Unload any loaded TestPackage.
        /// </summary>
        private void UnloadPackage()
        {
            ReleaseEngineRunner();
            ClearResults();
        }

        private void ClearResults()
        {
            LoadResult = null;
            _exploreResult = null;
            _exploreFilter = null;
        }

        /// <summary>
        /// Count the test cases that would be run under
        /// the specified filter. Returns zero if the
        /// package has not yet been loaded.
        /// </summary>
        /// <param name="filter">A TestFilter</param>
        /// <returns>The count of test cases</returns>
        private int CountTests(TestFilter filter)
        {
            if (!IsPackageLoaded && TestPackage.Settings.HasSetting(SettingDefinitions.MaxAgents))
                return 0;

            var stop = _currentRun.ShouldNotBeNull().Stop;
            return stop.IsRequested ? 0 : TestEngineRunner.CountTestCasesForRun(GetEngineRunner(), filter, stop);
        }

        // Marks the start of a run. Only RequestStop and ForcedStop are
        // passed on to the engine runner until EndRun is called.
        private void BeginRun()
        {
            lock (_runLock)
            {
                if (_currentRun is not null)
                    throw new InvalidOperationException("A test run is already in progress.");

                _forcedStopRequested = false;
                _currentRun = new RunState();
                Volatile.Write(ref _runInProgress, 1);
            }
        }

        // Returns whether this run's own timeout fired before the run ended.
        private bool EndRun()
        {
            RunState? run;
            lock (_runLock)
            {
                run = _currentRun;
                _currentRun = null;
                run?.StopTimer();
                Volatile.Write(ref _runInProgress, 0);
            }
            run?.Completed.Set();
            return run?.TimedOut ?? false;
        }

        private void StopRunTimer()
        {
            lock (_runLock)
                _currentRun?.StopTimer();
        }

        private void EnsureNoRunInProgress(string operation)
        {
            if (IsTestRunning)
                throw new InvalidOperationException($"{operation} cannot be called while a test run is in progress.");
        }

        /// <summary>
        /// Run the tests in the loaded TestPackage and return a test result. The tests
        /// are run synchronously and the listener interface is notified as it progresses.
        /// The caller must have called BeginRun. The run is ended here, whether it
        /// completes or throws.
        /// </summary>
        /// <param name="listener">An ITestEventHandler to receive events</param>
        /// <param name="filter">A TestFilter used to select tests</param>
        /// <returns>A TestEngineResult giving the result of the test execution</returns>
        private TestEngineResult RunTests(ITestEventListener? listener, TestFilter filter)
        {
            try
            {
                return RunTestsWhileMarkedRunning(listener, filter);
            }
            catch
            {
                ReleaseEngineRunner();
                ClearResults();
                EndRun();
                throw;
            }
        }

        private TestEngineResult RunTestsWhileMarkedRunning(ITestEventListener? listener, TestFilter filter)
        {
            _eventDispatcher.Listeners.Clear();
            _workItemTracker.Clear();
            _eventDispatcher.Listeners.Add(_workItemTracker);

            if (listener is not null)
                _eventDispatcher.Listeners.Add(listener);

            foreach (var extension in _extensionService.GetExtensions<ITestEventListener>())
                _eventDispatcher.Listeners.Add(extension);

            string clrVersion;
            string engineVersion;

            clrVersion = Environment.Version.ToString();
            engineVersion = Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "0.0.0.0";

            var startTime = DateTime.UtcNow;
            var startRunNode = XmlHelper.CreateTopLevelElement("start-run");
            startRunNode.AddAttribute("count", CountTests(filter).ToString());
            startRunNode.AddAttribute("start-time", XmlConvert.ToString(startTime, "u"));
            startRunNode.AddAttribute("engine-version", engineVersion);
            startRunNode.AddAttribute("clr-version", clrVersion);

            InsertCommandLineElement(startRunNode);

            _eventDispatcher.OnTestEvent(startRunNode.OuterXml);

            if (_testRunTimeout > 0)
            {
                lock (_runLock)
                {
                    var run = _currentRun;
                    if (run is not null)
                    {
                        // The handler is bound to this run, not to whatever run is current later.
                        var timer = new Timer(_testRunTimeout) { AutoReset = false };
                        timer.Elapsed += (_, _) => OnTestRunTimeout(run);
                        run.Timer = timer;
                        timer.Start();
                    }
                }
            }

            long startTicks = Stopwatch.GetTimestamp();

            // Separate calls to allow easy debugging.
            // First Run the test getting a result with separate XML for each assembly
            var runner = GetEngineRunner();
            RunStopState stop;
            lock (_runLock)
            {
                var run = _currentRun.ShouldNotBeNull();
                stop = run.Stop;
                run.ExecutionStarted = !stop.IsRequested;
            }
            var initialResult = TestEngineRunner.RunWithStop(runner, _eventDispatcher, filter, stop, TestPackage);

            // Stop accepting stop requests for this execution before deciding
            // whether its runner can be reused. A pending stop may still be
            // operating on the old runner, so release it after any stop.
            lock (_runLock)
            {
                var run = _currentRun.ShouldNotBeNull();
                run.ExecutionFinished = true;
                run.StopTimer();
            }

            if (stop.IsRequested)
            {
                ReleaseEngineRunner();
                ClearResults();
            }
            else
                CompleteEngineOperation();

            // After a forced stop, tests and suites that were running may never
            // report completion, for example because their agent was killed.
            // Report them as cancelled, so that listeners see every item finish.
            if (_forcedStopRequested)
                _workItemTracker.SendPendingTestCompletionEvents(_eventDispatcher);

            // Next adjust the results adding aggregate layers for each project
            var adjustedResult = AdjustResultForProjects(initialResult);

            // Finally, create a single top-level aggregate result
            var finalResult = adjustedResult.MakeTestRunResult(TestPackage);

            // These are inserted in reverse order, since each is added as the first child.
            InsertFilterElement(finalResult.Xml, filter);

            // Add the command-line element
            InsertCommandLineElement(finalResult.Xml);

            // Insert additional top-level information not present in lower layers
            finalResult.Xml.AddAttribute("engine-version", engineVersion);
            finalResult.Xml.AddAttribute("clr-version", clrVersion);
            double duration = (double)(Stopwatch.GetTimestamp() - startTicks) / Stopwatch.Frequency;
            finalResult.Xml.AddAttribute("start-time", XmlConvert.ToString(startTime, "u"));
            finalResult.Xml.AddAttribute("end-time", XmlConvert.ToString(DateTime.UtcNow, "u"));
            finalResult.Xml.AddAttribute("duration", duration.ToString("0.000000", NumberFormatInfo.InvariantInfo));

            // End the run before sending the final event, so that a listener
            // may respond to it by calling Explore, Reload or another run.
            // Report the run timeout separately from ordinary cancellation.
            if (EndRun())
                finalResult.Xml.AddAttribute("timed-out", "true");

            _eventDispatcher.OnTestEvent(finalResult.Xml.OuterXml);

            return finalResult;
        }

        private void OnTestRunTimeout(RunState run)
        {
            // The timer may fire just as its run ends, or that run may end and
            // another start while this handler runs. Act only on our own run.
            ITestEngineRunner? runner;
            lock (_runLock)
            {
                if (!ReferenceEquals(_currentRun, run) || run.ExecutionFinished)
                    return;

                run.TimedOut = true;

                // Capture only the runner associated with this timer.
                runner = RecordStopRequest();
            }

            runner?.RequestStop();

            if (run.Completed.Wait(StopWaitTimeout))
                return;

            // Check again under the lock, so a new run can't start before the stop.
            lock (_runLock)
            {
                if (ReferenceEquals(_currentRun, run))
                    ForcedStopCurrentRun();
            }
        }

        private AsyncTestEngineResult RunTestsAsync(ITestEventListener? listener, TestFilter filter)
        {
            var testRun = new AsyncTestEngineResult();

            using (var worker = new BackgroundWorker())
            {
                worker.DoWork += (s, ea) =>
                {
                    var result = RunTests(listener, filter);
                    testRun.SetResult(result);
                };

                worker.RunWorkerAsync();
            }

            return testRun;
        }

        private static void InsertCommandLineElement(XmlNode resultNode)
        {
            var doc = resultNode.OwnerDocument;

            if (doc is null)
            {
                return;
            }

            XmlNode cmd = doc.CreateElement("command-line");
            resultNode.InsertAfter(cmd, null);

            var cdata = doc.CreateCDataSection(Environment.CommandLine);
            cmd.AppendChild(cdata);
        }

        private static void InsertFilterElement(XmlNode resultNode, TestFilter filter)
        {
            // Convert the filter to an XmlNode
            var tempNode = XmlHelper.CreateXmlNode(filter.Text);

            // Don't include it if it's an empty filter
            if (tempNode.ChildNodes.Count <= 0)
            {
                return;
            }

            var doc = resultNode.OwnerDocument;
            if (doc is null)
            {
                return;
            }

            var filterElement = doc.ImportNode(tempNode, true);
            resultNode.InsertAfter(filterElement, null);
        }
    }
}
