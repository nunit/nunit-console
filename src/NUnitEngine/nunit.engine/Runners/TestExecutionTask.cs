// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System;

namespace NUnit.Engine.Runners
{
    internal class TestExecutionTask : ITestExecutionTask
    {
        private readonly ITestEngineRunner _runner;
        private readonly ITestEventListener _listener;
        private readonly TestFilter _filter;
        private readonly RunStopState? _stop;
        private readonly TestPackage? _package;
        private volatile TestEngineResult? _result;
        private bool _hasExecuted = false;
        private Exception? _unloadException;

        public TestExecutionTask(ITestEngineRunner runner, ITestEventListener listener, TestFilter filter)
            : this(runner, listener, filter, null, null)
        {
        }

        internal TestExecutionTask(ITestEngineRunner runner, ITestEventListener listener, TestFilter filter, RunStopState? stop, TestPackage? package)
        {
            _stop = stop;
            _package = package;
            _filter = filter;
            _listener = listener;
            _runner = runner;
        }

        public void Execute()
        {
            _hasExecuted = true;
            try
            {
                _result = _stop is not null && _package is not null
                    ? TestEngineRunner.RunWithStop(_runner, _listener, _filter, _stop, _package)
                    : _runner.Run(_listener, _filter);
            }
            finally
            {
                // Only a successfully completed modern in-process runner is reused.
                // Release other agents immediately, even in a multi-assembly run.
                if (_result is null || _stop?.IsRequested != false ||
                    _runner is not TestEngineRunner { RetainAfterOperation: true })
                {
                    try
                    {
                        _runner.Dispose();
                    }
                    catch (Exception e)
                    {
                        _unloadException = e;
                    }
                }
            }
        }

        public TestEngineResult? Result
        {
            get
            {
                Guard.OperationValid(_hasExecuted, "Can not access result until task has been executed");
                return _result;
            }
        }

        /// <summary>
        /// Stored exception thrown during test assembly unload.
        /// </summary>
        public Exception? UnloadException
        {
            get
            {
                Guard.OperationValid(_hasExecuted, "Can not access thrown exceptions until task has been executed");
                return _unloadException;
            }
        }
    }
}
