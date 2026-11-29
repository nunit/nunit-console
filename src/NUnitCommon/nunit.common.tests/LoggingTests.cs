// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using NUnit.Framework;
using System;
using System.IO;
using System.Security.Cryptography.X509Certificates;

namespace NUnit.Engine
{
    public class LoggingTests
    {
        private static readonly InternalTraceLevel[] LEVELS = [InternalTraceLevel.Error, InternalTraceLevel.Warning, InternalTraceLevel.Info, InternalTraceLevel.Debug];

        [Test, Combinatorial]
        public void LoggerSelectsMessagesToWrite(
            [ValueSource(nameof(LEVELS))] InternalTraceLevel logLevel,
            [ValueSource(nameof(LEVELS))] InternalTraceLevel msgLevel,
            [Values] bool echo)
        {
            var logWriter = new StringWriter();
            var logger = new Logger("MyLogger", logLevel, new InternalTraceWriter(logWriter), echo);

            Assert.That(logger.Name, Is.EqualTo("MyLogger"));
            Assert.That(logger.TraceLevel, Is.EqualTo(logLevel));
            Assert.That(logger.EchoToConsole, Is.EqualTo(echo));

            string msg = "This is my message";
            string logOutput = string.Empty;
            string consoleOutput = string.Empty;

            var originalOut = Console.Out;

            using (var consoleWriter = new StringWriter())
                try
                {
                    Console.SetOut(consoleWriter);
                    switch (msgLevel)
                    {
                        case InternalTraceLevel.Error:
                            logger.Error(msg);
                            break;
                        case InternalTraceLevel.Warning:
                            logger.Warning(msg);
                            break;
                        case InternalTraceLevel.Info:
                            logger.Info(msg);
                            break;
                        case InternalTraceLevel.Debug:
                            logger.Debug(msg);
                            break;
                    }

                    logOutput = logWriter.ToString();
                    consoleOutput = consoleWriter.ToString();
                }
                finally
                {
                    Console.SetOut(originalOut);
                }

            CheckOutput(logOutput, msgLevel);
            if (echo)
                CheckOutput(consoleOutput, msgLevel);
            else
                Assert.That(consoleOutput, Is.Empty);

            void CheckOutput(string output, InternalTraceLevel level)
            {
                if (logLevel >= level)
                {
                    Assert.That(output, Contains.Substring($" {level} "));
                    Assert.That(output, Does.EndWith($"MyLogger: {msg}" + System.Environment.NewLine));
                }
                else
                    Assert.That(output, Is.Empty);
            }
        }

        [Test]
        public void GetLoggerWithDefaultTraceLevel()
        {
            var logger = InternalTrace.GetLogger("MyLogger");
            Assert.That(logger.Name, Is.EqualTo("MyLogger"));
            Assert.That(logger.TraceLevel, Is.EqualTo(InternalTrace.DefaultTraceLevel));
            Assert.That(logger.EchoToConsole, Is.False);
        }

        [TestCaseSource(nameof(LEVELS))]
        public void GetLoggerWithSpecifiedTraceLevel(InternalTraceLevel level)
        {
            var logger = InternalTrace.GetLogger("MyLogger", level);
            Assert.That(logger.Name, Is.EqualTo("MyLogger"));
            Assert.That(logger.TraceLevel, Is.EqualTo(level));
            Assert.That(logger.EchoToConsole, Is.False);
        }

        // Most loggers are static fields, created with the default level before the
        // trace is initialized. They must follow the level the trace is given later.
        // See nunit/nunit-console#1976.
        [TestCaseSource(nameof(LEVELS))]
        public void LoggerWithDefaultLevelFollowsTraceLevelSetLater(InternalTraceLevel traceLevel)
        {
            var logWriter = new StringWriter();
            var traceWriter = new InternalTraceWriter(logWriter);
            var logger = traceWriter.GetLogger("MyLogger", InternalTraceLevel.Default, false);

            traceWriter.Initialize(traceLevel);
            logger.Error("error message");
            logger.Debug("debug message");

            Assert.That(logger.TraceLevel, Is.EqualTo(traceLevel));
            Assert.That(logWriter.ToString(), Does.Contain("error message"));
            if (traceLevel >= InternalTraceLevel.Debug)
                Assert.That(logWriter.ToString(), Does.Contain("debug message"));
            else
                Assert.That(logWriter.ToString(), Does.Not.Contain("debug message"));
        }

        [TestCase(InternalTraceLevel.Default, TestName = "LoggerWithDefaultLevelWritesNothingBeforeTraceIsInitialized")]
        [TestCase(InternalTraceLevel.Off, TestName = "LoggerWithDefaultLevelWritesNothingWhenTraceIsOff")]
        public void LoggerWithDefaultLevelWritesNothing(InternalTraceLevel traceLevel)
        {
            var logWriter = new StringWriter();
            var traceWriter = new InternalTraceWriter(logWriter);
            var logger = traceWriter.GetLogger("MyLogger", InternalTraceLevel.Default, false);

            if (traceLevel != InternalTraceLevel.Default)
                traceWriter.Initialize(traceLevel);
            logger.Error("error message");

            Assert.That(logWriter.ToString(), Is.Empty);
        }

        [Test]
        public void LoggerWithExplicitLevelIgnoresTraceLevel()
        {
            var logWriter = new StringWriter();
            var traceWriter = new InternalTraceWriter(logWriter);
            var logger = traceWriter.GetLogger("MyLogger", InternalTraceLevel.Error, false);

            traceWriter.Initialize(InternalTraceLevel.Debug);
            logger.Debug("debug message");

            Assert.That(logWriter.ToString(), Is.Empty);
        }
    }
}
