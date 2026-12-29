// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using NUnit.Common;
using NUnit.Engine.Communication.Transports.Tcp;
using NUnit.Engine.Services;
using System;
using System.Diagnostics.CodeAnalysis;
using System.Xml;

namespace NUnit.Engine.Runners
{
    /// <summary>
    /// ProcessRunner loads and runs a set of tests in a single agent process.
    /// </summary>
    internal class ProcessRunner : TestEngineRunner
    {
        // ProcessRunner is given a TestPackage containing a single assembly.
        // It loads and runs the test assembly in a single remote agent process.

        private static readonly Logger log = InternalTrace.GetLogger(typeof(ProcessRunner));

        private readonly TestAgentService _agency;

        private ITestAgent? _agent;
        private ITestEngineRunner? _remoteRunner;
        private TestEngineResult? _preRunAcquisitionFailure;
        private bool OperationFailed { get; set; }

        // Set by ForcedStop when it kills the agent process. Until the agent is
        // released, a failed run is reported as cancelled and Unload skips the dead agent.
        private volatile bool _agentTerminated;

        // A modern in-process agent cannot unload the test assembly and reset its
        // framework's static state as a separate process can. Reuse its loaded
        // runner to preserve test IDs and the results of discovery.
        internal override bool RetainAfterOperation
        {
            get
            {
#if NETFRAMEWORK
                return false;
#else
                return !_disposed && !_agentTerminated && !OperationFailed && _remoteRunner is not null &&
                    _agent is not null && _agency.IsInProcessAgent(_agent);
#endif
            }
        }

        public ProcessRunner(IServiceLocator services, TestPackage package) : base(services, package)
        {
            _agency = Services.GetService<TestAgentService>();

            // Ensure that the TestPackage represents an assembly.
            Guard.ArgumentValid(!TestPackage.HasSubPackages, $"{GetType().Name} requires a package with a single assembly", nameof(package));
        }

        /// <summary>
        /// Explore a TestPackage and return information about
        /// the tests found.
        /// </summary>
        /// <param name="filter">A TestFilter used to select tests</param>
        /// <returns>A TestEngineResult.</returns>
        public override TestEngineResult Explore(TestFilter filter)
        {
            try
            {
                CreateAgentAndRunnerIfNeeded();
                return _remoteRunner.Explore(filter);
            }
            catch (Exception e)
            {
                OperationFailed = true;
                log.Error("Failed to run remote tests {0}", ExceptionHelper.BuildMessageAndStackTrace(e));
                return CreateFailedResult(e);
            }
        }

        /// <summary>
        /// Load a TestPackage for possible execution
        /// </summary>
        /// <returns>A TestEngineResult.</returns>
        protected override TestEngineResult LoadPackage()
        {
            Guard.OperationValid(TestPackage is not null, "Calling LoadPackage with null TestPackage");

            log.Info("Loading " + TestPackage.Name);
            Unload();

            try
            {
                CreateAgentAndRunnerIfNeeded();

                var loadResult = _remoteRunner.Load();

                // TODO: Make this conditional on a package setting
                var doc = loadResult.Xml.OwnerDocument.ShouldNotBeNull();
                XmlNode strategies = doc.CreateElement("strategies");
                loadResult.Xml.InsertAfter(strategies, null);

                return loadResult;
            }
            catch (Exception)
            {
                // TODO: Check if this is really needed
                // Clean up if the load failed
                Unload();
                throw;
            }
        }

        /// <summary>
        /// Unload any loaded TestPackage and clear
        /// the reference to the remote runner.
        /// </summary>
        public override void UnloadPackage()
        {
            if (_agentTerminated)
            {
                // The agent process is gone, so there is nothing to unload.
                _remoteRunner = null;
                return;
            }

            try
            {
                if (_remoteRunner is not null)
                {
                    log.Info("Unloading " + TestPackage.Name);
                    _remoteRunner.Unload();
                    _remoteRunner = null;
                }
            }
            catch (Exception e)
            {
                log.Warning("Failed to unload the remote runner. {0}", ExceptionHelper.BuildMessageAndStackTrace(e));
                _remoteRunner = null;
                throw;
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
            return CountTestCases(filter, false);
        }

        internal override int CountTestCasesForRun(TestFilter filter)
        {
            _preRunAcquisitionFailure = null;
            return CountTestCases(filter, true);
        }

        private int CountTestCases(TestFilter filter, bool forRun)
        {
            try
            {
                CreateAgentAndRunnerIfNeeded();

                return forRun && IsRunStopRequested ? 0 : _remoteRunner.CountTestCases(filter);
            }
            catch (Exception e)
            {
                OperationFailed = true;
                log.Error("Failed to count remote tests {0}", ExceptionHelper.BuildMessageAndStackTrace(e));

                // If acquisition failed during the count for this run, report
                // that failure when running the assembly instead of waiting
                // for a second acquisition. A separate count or run may retry.
                if (forRun && _agent is null)
                    _preRunAcquisitionFailure = CreateFailedResult(e);

                return 0;
            }
        }

        /// <summary>
        /// Run the tests in a loaded TestPackage
        /// </summary>
        /// <param name="listener">An ITestEventHandler to receive events</param>
        /// <param name="filter">A TestFilter used to select tests</param>
        /// <returns>A TestResult giving the result of the test execution</returns>
        protected override TestEngineResult RunTests(ITestEventListener listener, TestFilter filter)
        {
            Guard.OperationValid(TestPackage.IsAssemblyPackage, "TestPackage is not an assembly package");

            log.Info("Running " + TestPackage.Name);

            var acquisitionFailure = TakePreRunAcquisitionFailure();
            if (acquisitionFailure is not null)
                return acquisitionFailure;

            try
            {
                CreateAgentAndRunnerIfNeeded();

                if (IsRunStopRequested)
                    return RunStopState.Cancelled(TestPackage);

                var result = _remoteRunner is TestAgentTcpProxy proxy
                    ? proxy.RunWithStop(listener, filter, CurrentRunStop, TestPackage)
                    : _remoteRunner.Run(listener, filter);
                var doc = result.Xml.OwnerDocument.ShouldNotBeNull();
                var resultSettings = result.Xml.SelectSingleNode("settings");

                if (resultSettings is not null)
                {
                    foreach (var packageSetting in TestPackage.Settings)
                    {
                        var setting = doc.CreateElement("setting");
                        setting.AddAttribute("name", packageSetting.Name);
                        setting.AddAttribute("value", packageSetting.Value?.ToString() ?? string.Empty);
                        resultSettings.AppendChild(setting);
                    }
                }

                return result;
            }
            catch (Exception e) when (_agentTerminated)
            {
                log.Info($"Run of {TestPackage.Name} was forcibly stopped: {e.Message}");
                ReleaseTerminatedAgent();
                return CreateCancelledResult();
            }
            catch (Exception e)
            {
                OperationFailed = true;
                log.Error("Failed to run remote tests {0}", ExceptionHelper.BuildMessageAndStackTrace(e));
                return CreateFailedResult(e);
            }
        }

        /// <summary>
        /// Start a run of the tests in the loaded TestPackage, returning immediately.
        /// The tests are run asynchronously and the listener interface is notified
        /// as it progresses.
        /// </summary>
        /// <param name="listener">An ITestEventHandler to receive events</param>
        /// <param name="filter">A TestFilter used to select tests</param>
        /// <returns>An AsyncTestRun that will provide the result of the test execution</returns>
        protected override AsyncTestEngineResult RunTestsAsync(ITestEventListener listener, TestFilter filter)
        {
            log.Info("Running " + TestPackage.Name + " (async)");

            var acquisitionFailure = TakePreRunAcquisitionFailure();
            if (acquisitionFailure is not null)
            {
                var result = new AsyncTestEngineResult();
                result.SetResult(acquisitionFailure);
                return result;
            }

            try
            {
                CreateAgentAndRunnerIfNeeded();

                return _remoteRunner.RunAsync(listener, filter);
            }
            catch (Exception e)
            {
                log.Error("Failed to run remote tests {0}", ExceptionHelper.BuildMessageAndStackTrace(e));
                var result = new AsyncTestEngineResult();
                result.SetResult(CreateFailedResult(e));
                return result;
            }
        }

        /// <summary>
        /// Request the current test run to stop. If no tests are running,
        /// the call is ignored.
        /// </summary>
        public override void RequestStop()
        {
            RecordRunStop();
            try
            {
                _remoteRunner?.RequestStop();
            }
            catch (Exception e)
            {
                log.Error("Failed to stop the remote run. {0}", ExceptionHelper.BuildMessageAndStackTrace(e));
            }
        }

        /// <summary>
        /// Force the current test run to stop by killing the agent process. If the
        /// agent's provider can't terminate it, the request is passed on to the agent.
        /// If there is no agent, the call is ignored.
        /// </summary>
        public override void ForcedStop()
        {
            RecordRunStop();
            var agent = _agent;
            if (agent is null)
                return;

            try
            {
                // Set before the kill, since the run thread sees the broken connection at once.
                _agentTerminated = true;

                if (_agency.TerminateAgent(agent))
                {
                    log.Info("Terminated the agent for " + TestPackage.Name);
                    return;
                }

                _agentTerminated = false;
                _remoteRunner?.ForcedStop();
            }
            catch (Exception e)
            {
                _agentTerminated = false;
                log.Error("Failed to stop the remote run. {0}", ExceptionHelper.BuildMessageAndStackTrace(e));
            }
        }

        // Returns a terminated agent to its provider, so that the next
        // call acquires a new agent.
        private void ReleaseTerminatedAgent()
        {
            _remoteRunner = null;

            if (_agent is not null)
            {
                try
                {
                    _agency.ReturnAgent(_agent);
                }
                catch (Exception e)
                {
                    log.Warning("Failed to return the terminated agent. {0}", ExceptionHelper.BuildMessageAndStackTrace(e));
                }
                finally
                {
                    _agent = null;
                }
            }

            _agentTerminated = false;
        }
        protected override void Dispose(bool disposing)
        {
            // Disposal has to perform two actions, unloading the runner and
            // returning the agent to its provider. Both must be tried even if one fails so
            // there can be up to two independent errors to be reported
            // through an NUnitEngineException. We do that by combining messages.
            if (!_disposed && disposing)
            {
                _disposed = true;

                Exception? unloadException = null;

                try
                {
                    Unload();
                }
                catch (Exception ex)
                {
                    // Save and log the unload error
                    unloadException = ex;
                    log.Error(ExceptionHelper.BuildMessage(ex));
                    log.Error(ExceptionHelper.BuildMessageAndStackTrace(ex));
                }

                if (_agent is not null)
                {
                    try
                    {
                        log.Debug("Returning agent to its provider");
                        _agency.ReturnAgent(_agent);
                    }
                    catch (NUnitEngineUnloadException ex) when (unloadException is not null)
                    {
                        // Both kinds of errors, throw exception with combined message
                        throw new NUnitEngineUnloadException(ExceptionHelper.BuildMessage(unloadException) + Environment.NewLine + ex.Message);
                    }
                    finally
                    {
                        _agent = null;
                    }
                }

                if (unloadException is not null)
                    throw new NUnitEngineUnloadException("The agent was released after an error while unloading the runner.", unloadException);
            }
        }

        [MemberNotNull(nameof(_agent), nameof(_remoteRunner))]
        private void CreateAgentAndRunnerIfNeeded()
        {
            // An agent killed while no run was in progress is replaced here.
            if (_agentTerminated)
                ReleaseTerminatedAgent();

            if (_agent is null)
            {
                // Increase the timeout to give time to attach a debugger
                bool debug = TestPackage.Settings.GetValueOrDefault(SettingDefinitions.DebugAgent) ||
                             TestPackage.Settings.GetValueOrDefault(SettingDefinitions.PauseBeforeRun);

                _agent = _agency.GetAgent(TestPackage);
            }

            if (_remoteRunner is null)
                _remoteRunner = _agent.CreateRunner(TestPackage);
        }

        // Used for testing
        internal void ForceRemoteRunnerCreation()
        {
            _agent = _agency.GetAgent(TestPackage);
            _remoteRunner = _agent.CreateRunner(TestPackage);
        }

        private TestEngineResult CreateFailedResult(Exception e)
        {
            string? agentExitMessage = _agent is not null ? _agency.GetAgentExitMessage(_agent.Id) : null;
            if (agentExitMessage is not null)
                e = new NUnitEngineException(agentExitMessage, e);

            return CreateFailedResult("Error", ExceptionHelper.BuildMessage(e), ExceptionHelper.BuildMessageAndStackTrace(e));
        }

        /// <summary>
        /// Consumes the failure from the count immediately preceding this run.
        /// </summary>
        private TestEngineResult? TakePreRunAcquisitionFailure()
        {
            var failure = _preRunAcquisitionFailure;
            _preRunAcquisitionFailure = null;
            return failure;
        }

        private TestEngineResult CreateCancelledResult()
        {
            return CreateFailedResult("Cancelled", "The test run was forcibly stopped and the agent process was terminated.", null);
        }

        private TestEngineResult CreateFailedResult(string label, string message, string? stackTrace)
        {
            var suite = XmlHelper.CreateTopLevelElement("test-suite");
            XmlHelper.AddAttribute(suite, "type", "Assembly");
            XmlHelper.AddAttribute(suite, "id", TestPackage.ID);
            XmlHelper.AddAttribute(suite, "name", TestPackage.Name ?? string.Empty);
            XmlHelper.AddAttribute(suite, "fullname", TestPackage.FullName ?? string.Empty);
            XmlHelper.AddAttribute(suite, "runstate", "NotRunnable");
            XmlHelper.AddAttribute(suite, "testcasecount", "1");
            XmlHelper.AddAttribute(suite, "result", "Failed");
            XmlHelper.AddAttribute(suite, "label", label);
            XmlHelper.AddAttribute(suite, "start-time", DateTime.UtcNow.ToString("u"));
            XmlHelper.AddAttribute(suite, "end-time", DateTime.UtcNow.ToString("u"));
            XmlHelper.AddAttribute(suite, "duration", "0.001");
            XmlHelper.AddAttribute(suite, "total", "1");
            XmlHelper.AddAttribute(suite, "passed", "0");
            XmlHelper.AddAttribute(suite, "failed", "1");
            XmlHelper.AddAttribute(suite, "inconclusive", "0");
            XmlHelper.AddAttribute(suite, "skipped", "0");
            XmlHelper.AddAttribute(suite, "asserts", "0");

            var failure = suite.AddElement("failure");
            failure.AddElementWithCDataSection("message", message);
            if (stackTrace is not null)
                failure.AddElementWithCDataSection("stack-trace", stackTrace);

            return new TestEngineResult(suite);
        }
    }
}
