// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System;
using System.IO;
using NUnit.Framework;

namespace NUnit.Engine.Internal
{
    public class InternalTraceWriterTests
    {
        private string _tempDir;

        [SetUp]
        public void CreateTempDirectory()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "nunit-trace-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
        }

        [TearDown]
        public void DeleteTempDirectory()
        {
            Directory.Delete(_tempDir, true);
        }

        [TestCase("trace.log")]
        [TestCase("new/trace.log")]
        [TestCase("new/nested/trace.log")]
        public void LogIsWrittenWhetherOrNotTheDirectoryExists(string relativePath)
        {
            string logPath = Path.Combine(_tempDir, relativePath);

            using (var writer = new InternalTraceWriter(logPath))
                writer.WriteLine("message");

            Assert.That(File.ReadAllText(logPath), Does.StartWith("message"));
        }

        [Test]
        public void LogPathMayBeAFileNameAlone()
        {
            string logName = "nunit-trace-" + Guid.NewGuid().ToString("N") + ".log";

            try
            {
                using (var writer = new InternalTraceWriter(logName))
                    writer.WriteLine("message");

                Assert.That(File.ReadAllText(logName), Does.StartWith("message"));
            }
            finally
            {
                File.Delete(logName);
            }
        }
    }
}
