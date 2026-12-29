// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System;
using System.Collections.Generic;
using NUnit.Common;

namespace NUnit.Engine.Runners
{
    /// <summary>
    /// AggregatingTestRunner runs tests using multiple subordinate runners
    /// and combines the results. The individual runners may be run in parallel
    /// if a derived class sets the LevelOfParallelism property in its constructor.
    /// MultipleAssemblyProcessRunner is currently the only derived class, but
    /// we expect new derived types to be created so this base class is retained.
    /// </summary>
    /// <remarks>
    /// AggregatingTestRunner may be called with a TestPackage that specifies a single
    /// assembly, multiple assemblies, a single project, multiple projects or any
    /// combination of projects and assemblies. In all cases, it extracts a list of the
    /// actual assemblies to be run and creates a separate runner for each of them.
    /// </remarks>
    /// <remarks>
    /// </remarks>
    internal class AggregatingTestRunner : TestEngineRunner
    {
        private int _processorCount;

        private static readonly Logger log = InternalTrace.GetLogger(typeof(AggregatingTestRunner));

        // TODO: Determine whether AggregatingTestRunner needs to create an XML result
        // node for a project or if that responsibility can be delegated to the individual
        // runners it creates.
        private List<ITestEngineRunner>? _runners;
        private readonly object _runnersLock = new object();
        private readonly Dictionary<int, ITestEngineRunner> _retainedRunners = new();

        // Exceptions from unloading individual runners are caught and rethrown
        // on AggregatingTestRunner disposal, to allow TestResults to be
        // written and execution of other runners to continue.
        private readonly List<Exception> _unloadExceptions = new List<Exception>();

        // Public for testing purposes
        public virtual int LevelOfParallelism
        {
            get
            {
                var maxAgents = TestPackage.Settings.HasSetting(SettingDefinitions.MaxAgents)
                    ? TestPackage.Settings.GetValueOrDefault(SettingDefinitions.MaxAgents)
                    : _processorCount;
                return Math.Min(TestPackages.Count, maxAgents);
            }
        }

        // Exposed for use by tests
        public IList<ITestEngineRunner> Runners
        {
            get
            {
                if (_runners is null)
                {
                    var runners = new List<ITestEngineRunner>();
                    for (int i = 0; i < TestPackages.Count; i++)
                    {
                        var package = TestPackages[i];
                        var runner = _retainedRunners.TryGetValue(i, out var retained)
                            ? retained : CreateRunner(package);
                        log.Debug($"Using {runner.GetType()} for {package.Name}");
                        runners.Add(runner);
                    }

                    lock (_runnersLock)
                    {
                        _runners = runners;
                        _retainedRunners.Clear();
                    }
                }

                return _runners;
            }
        }

        public AggregatingTestRunner(IServiceLocator services, TestPackage package, int processorCount = 0) : base(services, package)
        {
            Guard.ArgumentValid(TestRunnerFactory is not null, "TestRunnerFactory service not available", nameof(services));

            _processorCount = processorCount > 0 ? processorCount : Environment.ProcessorCount;
        }

        /// <summary>
        /// Explore a TestPackage and return information about
        /// the tests found.
        /// </summary>
        /// <param name="filter">A TestFilter used to select tests</param>
        /// <returns>A TestEngineResult.</returns>
        public override TestEngineResult Explore(TestFilter filter)
        {
            var results = new List<TestEngineResult>();

            foreach (ITestEngineRunner runner in Runners)
                results.Add(runner.Explore(filter));

            return ResultHelper.Merge(results);
        }

        /// <summary>
        /// Load a TestPackage for possible execution
        /// </summary>
        /// <returns>A TestEngineResult.</returns>
        protected override TestEngineResult LoadPackage()
        {
            var results = new List<TestEngineResult>();

            foreach (var runner in Runners)
                results.Add(runner.Load());

            return ResultHelper.Merge(results);
        }

        /// <summary>
        /// Unload any loaded TestPackages.
        /// </summary>
        public override void UnloadPackage()
        {
            foreach (ITestEngineRunner runner in ExistingRunners())
            {
                try
                {
                    runner.Unload();
                }
                catch (Exception e)
                {
                    _unloadExceptions.Add(e);
                }
            }
        }

        /// <summary>
        /// Count the test cases that would be run under
        /// the specified filter.
        /// </summary>
        /// <param name="filter">A TestFilter</param>
        /// <returns>The count of test cases</returns>
        public override int CountTestCases(TestFilter filter)
        {
            int count = 0;

            foreach (ITestEngineRunner runner in Runners)
                count += runner.CountTestCases(filter);

            return count;
        }

        internal override int CountTestCasesForRun(TestFilter filter)
        {
            int count = 0;
            foreach (var runner in Runners)
                count += TestEngineRunner.CountTestCasesForRun(runner, filter, CurrentRunStop);

            return count;
        }

        /// <summary>
        /// Run the tests in a loaded TestPackage
        /// </summary>
        /// <param name="listener">An ITestEventHandler to receive events</param>
        /// <param name="filter">A TestFilter used to select tests</param>
        /// <returns>
        /// A TestEngineResult giving the result of the test execution.
        /// </returns>
        protected override TestEngineResult RunTests(ITestEventListener listener, TestFilter filter)
        {
            var results = new List<TestEngineResult>();

            // Each assembly's transient runner is disposed as soon as it finishes,
            // releasing its agent for the next assembly.
            if (LevelOfParallelism <= 1)
            {
                RunTestsSequentially(listener, filter, results);
            }
            else
            {
                RunTestsInParallel(listener, filter, results);
            }

            CollectRetainedRunners(true);

            return ResultHelper.Merge(results);
        }

        private void RunTestsSequentially(ITestEventListener listener, TestFilter filter, List<TestEngineResult> results)
        {
            log.Debug("Running test assemblies sequentially.");

            var packages = TestPackage.Select(p => !p.HasSubPackages);
            int index = 0;
            foreach (ITestEngineRunner runner in Runners)
            {
                var task = new TestExecutionTask(runner, listener, filter, CurrentRunStop, packages[index++]);
                task.Execute();
                LogResultsFromTask(task, results, _unloadExceptions);
            }
        }

        private void RunTestsInParallel(ITestEventListener listener, TestFilter filter, List<TestEngineResult> results)
        {
            log.Debug("Running test assemblies in parallel.");

            var workerPool = new ParallelTaskWorkerPool(LevelOfParallelism);
            var tasks = new List<TestExecutionTask>();

            var packages = TestPackage.Select(p => !p.HasSubPackages);
            int index = 0;
            foreach (ITestEngineRunner runner in Runners)
            {
                var task = new TestExecutionTask(runner, listener, filter, CurrentRunStop, packages[index++]);
                tasks.Add(task);
                workerPool.Enqueue(task);
            }

            workerPool.Start();
            workerPool.WaitAll();

            foreach (var task in tasks)
                LogResultsFromTask(task, results, _unloadExceptions);
        }

        /// <summary>
        /// Request the current test run to stop. If no tests are running,
        /// the call is ignored.
        /// </summary>
        public override void RequestStop()
        {
            RecordRunStop();
            ITestEngineRunner[] runners;
            lock (_runnersLock)
                runners = _runners?.ToArray() ?? Array.Empty<ITestEngineRunner>();

            foreach (var runner in runners)
                runner.RequestStop();
        }

        /// <summary>
        /// Force the current test run to stop, killing threads or processes if necessary.
        /// If no tests are running, the call is ignored.
        /// </summary>
        public override void ForcedStop()
        {
            RecordRunStop();
            ITestEngineRunner[] runners;
            lock (_runnersLock)
                runners = _runners?.ToArray() ?? Array.Empty<ITestEngineRunner>();

            foreach (var runner in runners)
                runner.ForcedStop();
        }

        /// <summary>
        /// Releases transient children after discovery or counting, retaining only
        /// the children whose loaded tests must survive the operation.
        /// </summary>
        internal override bool CompleteOperation()
        {
            CollectRetainedRunners(false);
            // Without retained children Dispose reports these errors to the master.
            // If the aggregate remains alive, report completed transient cleanup
            // errors now instead of deferring them until some later operation.
            if (_retainedRunners.Count > 0 && _unloadExceptions.Count > 0)
            {
                var error = new NUnitEngineUnloadException(_unloadExceptions);
                log.Error("Error disposing engine runner: {0}", ExceptionHelper.BuildMessageAndStackTrace(error));
                _unloadExceptions.Clear();
            }
            return _retainedRunners.Count > 0;
        }

        // During a run TestExecutionTask has already disposed transient children.
        // For other operations we dispose them here, without retaining their agents
        // just because another assembly in the same package runs in-process.
        private void CollectRetainedRunners(bool afterRun)
        {
            List<ITestEngineRunner>? runners;
            lock (_runnersLock)
            {
                runners = _runners;
                if (runners is null)
                    return;

                for (int i = 0; i < runners.Count; i++)
                    if (runners[i] is TestEngineRunner { RetainAfterOperation: true })
                        _retainedRunners.Add(i, runners[i]);

                _runners = null;
            }

            if (!afterRun)
                foreach (var runner in runners)
                    if (runner is not TestEngineRunner { RetainAfterOperation: true })
                        DisposeRunner(runner);
        }

        // Unloading/disposal must not create a new set of child runners merely to
        // dispose them. At any time children belong to the active list or the
        // retained dictionary.
        private ITestEngineRunner[] ExistingRunners()
        {
            lock (_runnersLock)
                return _runners?.ToArray() ?? new List<ITestEngineRunner>(_retainedRunners.Values).ToArray();
        }

        private void DisposeRunner(ITestEngineRunner runner)
        {
            try
            {
                runner.Dispose();
            }
            catch (Exception e)
            {
                _unloadExceptions.Add(e);
            }
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);

            foreach (var runner in ExistingRunners())
                DisposeRunner(runner);

            lock (_runnersLock)
            {
                _runners = null;
                _retainedRunners.Clear();
            }

            if (_unloadExceptions.Count > 0)
                throw new NUnitEngineUnloadException(_unloadExceptions);
        }

        // Use TestRunnerFactory to decide the type of runner to be used for
        // each individual assembly. This may be overridden by a derived class.
        protected virtual ITestEngineRunner CreateRunner(TestPackage package)
        {
            return TestRunnerFactory.MakeTestRunner(package);
        }

        private static void LogResultsFromTask(TestExecutionTask task, List<TestEngineResult> results, List<Exception> unloadExceptions)
        {
            var result = task.Result;
            if (result is not null)
            {
                results.Add(result);
            }

            if (task.UnloadException is not null)
            {
                unloadExceptions.Add(task.UnloadException);
            }
        }
    }
}
