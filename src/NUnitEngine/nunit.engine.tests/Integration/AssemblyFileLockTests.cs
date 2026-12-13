// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using NUnit.Common;
using NUnit.Framework;

namespace NUnit.Engine.Integration
{
    /// <summary>
    /// A runner that is kept after an operation, as a GUI keeps it while showing
    /// the tests, must not keep the test assembly file locked.
    /// See nunit/nunit-console#1425.
    /// </summary>
    [Category("Integration")]
    [NonParallelizable]
    public class AssemblyFileLockTests
    {
        // The agent may take a moment to exit once its runner is disposed.
        private const int UNLOCK_TIMEOUT = 5000;

        private TestEngine _engine = null!;
        private string _tempDir = null!;
        private string _mockAssembly = null!;

        [SetUp]
        public void CreateEngine()
        {
            _engine = new TestEngine { InternalTraceLevel = InternalTraceLevel.Off };
            _engine.Initialize();

            // Work on a copy, so a lock left behind can't affect other tests.
#if NETFRAMEWORK
            const string runtimeDir = "net462";
#else
            const string runtimeDir = "net10.0";
#endif
            var testData = Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory, $"../testdata/{runtimeDir}"));
            Assert.That(Directory.Exists(testData), Is.True, $"Test data not found: {testData}");

            _tempDir = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
            Directory.CreateDirectory(_tempDir);
            foreach (var file in Directory.GetFiles(testData))
                File.Copy(file, Path.Combine(_tempDir, Path.GetFileName(file)));

            _mockAssembly = Path.Combine(_tempDir, "mock-assembly.dll");
        }

        [TearDown]
        public void DisposeEngine()
        {
            _engine.Dispose();

            try
            {
                Directory.Delete(_tempDir, true);
            }
            catch (IOException)
            {
                // Still locked when the test failed. The temp folder is cleaned up eventually.
            }
            catch (UnauthorizedAccessException)
            {
                // As above, for a locked DLL.
            }
        }

        [Test]
        public void AssemblyIsNotLockedAfterExplore()
        {
            using (var runner = _engine.GetRunner(new TestPackage(_mockAssembly)))
            {
                var tests = runner.Explore(TestFilter.Empty);
                Assert.That(tests.GetAttribute("testcasecount"), Is.Not.Null.And.Not.EqualTo("0"), tests.OuterXml);

                AssertNotLocked(_mockAssembly);
            }
        }

        [Test]
        public void AssemblyIsNotLockedAfterRun()
        {
            using (var runner = _engine.GetRunner(new TestPackage(_mockAssembly)))
            {
                var result = runner.Run(null, TestFilter.Empty);
                Assert.That(result.GetAttribute("total"), Is.Not.Null.And.Not.EqualTo("0"), result.OuterXml);

                AssertNotLocked(_mockAssembly);
            }
        }

        [Test]
        public void RunAfterExploreFindsTheSameTests()
        {
            using (var runner = _engine.GetRunner(new TestPackage(_mockAssembly)))
            {
                var tests = runner.Explore(TestFilter.Empty);
                var result = runner.Run(null, TestFilter.Empty);

                Assert.That(result.GetAttribute("total"), Is.EqualTo(tests.GetAttribute("testcasecount")));
            }
        }

        private static void AssertNotLocked(string path)
        {
            var stopwatch = Stopwatch.StartNew();
            while (true)
            {
                try
                {
                    // Fails while any other handle to the file is open,
                    // including the image of a loaded assembly.
                    using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                        return;
                }
                catch (IOException) when (stopwatch.ElapsedMilliseconds < UNLOCK_TIMEOUT)
                {
                    Thread.Sleep(100);
                }
                catch (IOException ex)
                {
                    Assert.Fail($"{Path.GetFileName(path)} is still locked after {UNLOCK_TIMEOUT} ms: {ex.Message}");
                }
            }
        }
    }
}
