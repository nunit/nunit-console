// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System.Threading;
using NUnit.Engine.Internal;

namespace NUnit.Engine.Runners
{
    /// <summary>
    /// Records a stop for one run, including runners which are still being
    /// created or have yet to enter execution.
    /// </summary>
    internal sealed class RunStopState
    {
        private int _requested;

        public bool IsRequested => Volatile.Read(ref _requested) != 0;

        public void Request() => Interlocked.Exchange(ref _requested, 1);

        /// <summary>
        /// Reports the assemblies left unexecuted by a stop. No individual
        /// test cases have started, so none are reported as completed.
        /// </summary>
        public static TestEngineResult Cancelled(TestPackage package)
        {
            var result = new TestEngineResult();
            foreach (var leaf in package.Select(p => !p.HasSubPackages()))
            {
                var suite = XmlHelper.CreateTopLevelElement("test-suite");
                suite.AddAttribute("type", "Assembly");
                suite.AddAttribute("id", leaf.ID);
                suite.AddAttribute("name", leaf.Name ?? string.Empty);
                suite.AddAttribute("fullname", leaf.FullName ?? string.Empty);
                suite.AddAttribute("result", "Failed");
                suite.AddAttribute("label", "Cancelled");
                suite.AddAttribute("total", "0");
                suite.AddAttribute("passed", "0");
                suite.AddAttribute("failed", "0");
                suite.AddAttribute("skipped", "0");
                suite.AddAttribute("inconclusive", "0");
                suite.AddAttribute("testcasecount", "0");
                suite.AddAttribute("asserts", "0");
                suite.AddElement("failure").AddElementWithCDataSection("message",
                    "The test run was stopped before this assembly started.");
                result.Add(suite);
            }
            return result;
        }
    }
}
