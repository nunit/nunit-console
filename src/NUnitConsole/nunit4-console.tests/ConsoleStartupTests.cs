// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System;
using System.Diagnostics;
using System.IO;
using NUnit.Framework;

namespace NUnit.ConsoleRunner
{
    /// <summary>
    /// Starts the real console in a child process, so that the engine's
    /// process-wide internal trace is set up exactly as it is for users.
    /// </summary>
    public class ConsoleStartupTests
    {
        private string _parentDir = null!;

        [SetUp]
        public void CreateParentDirectory()
        {
            _parentDir = Path.Combine(Path.GetTempPath(), "nunit-console-startup-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_parentDir);
        }

        [TearDown]
        public void DeleteParentDirectory()
        {
            Directory.Delete(_parentDir, true);
        }

        [Test]
        public void TraceIsWrittenToAWorkDirectoryThatDoesNotExistYet()
        {
            string workDir = Path.Combine(_parentDir, "work");

            var (exitCode, output) = RunConsole("--list-extensions", "--trace=Debug", $"--work={workDir}");

            Assert.That(exitCode, Is.Zero, output);
            Assert.That(Directory.GetFiles(workDir, "InternalTrace.*.log"), Is.Not.Empty, "No trace log was written");
        }

        private static (int ExitCode, string Output) RunConsole(params string[] arguments)
        {
            string testDirectory = TestContext.CurrentContext.TestDirectory;
            string args = string.Join(" ", Array.ConvertAll(arguments, arg => "\"" + arg + "\""));
#if NETFRAMEWORK
            var startInfo = new ProcessStartInfo(Path.Combine(testDirectory, "nunit-console.exe"), args);
#else
            var startInfo = new ProcessStartInfo("dotnet", "\"" + Path.Combine(testDirectory, "nunit-netcore-console.dll") + "\" " + args);
#endif
            startInfo.UseShellExecute = false;
            startInfo.RedirectStandardOutput = true;
            startInfo.RedirectStandardError = true;
            startInfo.WorkingDirectory = testDirectory;

            using var process = Process.Start(startInfo)!;
            var error = process.StandardError.ReadToEndAsync();
            string output = process.StandardOutput.ReadToEnd();
            Assert.That(process.WaitForExit(60000), Is.True, "The console did not exit");
            return (process.ExitCode, output + error.Result);
        }
    }
}
