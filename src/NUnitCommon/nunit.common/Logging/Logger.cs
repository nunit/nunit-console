// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System;
using System.IO;
using NUnit.Engine;

namespace NUnit
{
    /// <summary>
    /// Provides internal logging to the NUnit framework
    /// </summary>
    public class Logger
    {
        private const string TimeFmt = "HH:mm:ss.fff";
        private const string TraceFmt = "{0} {1,-5} [{2,2}] {3}: {4}";

        public string Name { get; }
        public bool EchoToConsole { get; }

        // The level the logger was created with. Default means "use the trace's level".
        private readonly InternalTraceLevel _level;

        /// <summary>
        /// Gets the level at which this logger writes. A logger created with the
        /// Default level uses the trace writer's level, looked up each time, because
        /// most loggers are static fields created before the trace is initialized.
        /// </summary>
        public InternalTraceLevel TraceLevel =>
            _level == InternalTraceLevel.Default ? TraceWriter.DefaultTraceLevel : _level;

        public InternalTraceWriter TraceWriter { get; }

        /// <summary>
        /// Initializes a new instance of the <see cref="Logger"/> class.
        /// </summary>
        /// <param name="fullName">The name.</param>
        /// <param name="level">The log level.</param>
        /// <param name="traceWriter">The writer where logs are sent.</param>
        internal Logger(string fullName, InternalTraceLevel level, InternalTraceWriter traceWriter, bool echo = false)
        {
            _level = level;
            TraceWriter = traceWriter;

            var index = fullName.LastIndexOf('.');
            Name = index >= 0 ? fullName.Substring(index + 1) : fullName;

            EchoToConsole = echo;
        }

        /// <summary>
        /// Logs the message at error level.
        /// </summary>
        /// <param name="message">The message.</param>
        public void Error(string message)
        {
            Log(InternalTraceLevel.Error, message);
        }

        /// <summary>
        /// Logs the message at error level.
        /// </summary>
        /// <param name="format">The message.</param>
        /// <param name="args">The message arguments.</param>
        public void Error(string format, params object[] args)
        {
            Log(InternalTraceLevel.Error, format, args);
        }

        /// <summary>
        /// Logs the message at warm level.
        /// </summary>
        /// <param name="message">The message.</param>
        public void Warning(string message)
        {
            Log(InternalTraceLevel.Warning, message);
        }

        /// <summary>
        /// Logs the message at warning level.
        /// </summary>
        /// <param name="format">The message.</param>
        /// <param name="args">The message arguments.</param>
        public void Warning(string format, params object[] args)
        {
            Log(InternalTraceLevel.Warning, format, args);
        }

        /// <summary>
        /// Logs the message at info level.
        /// </summary>
        /// <param name="message">The message.</param>
        public void Info(string message)
        {
            Log(InternalTraceLevel.Info, message);
        }

        /// <summary>
        /// Logs the message at info level.
        /// </summary>
        /// <param name="format">The message.</param>
        /// <param name="args">The message arguments.</param>
        public void Info(string format, params object[] args)
        {
            Log(InternalTraceLevel.Info, format, args);
        }

        /// <summary>
        /// Logs the message at debug level.
        /// </summary>
        /// <param name="message">The message.</param>
        public void Debug(string message)
        {
            Log(InternalTraceLevel.Verbose, message);
        }

        /// <summary>
        /// Logs the message at debug level.
        /// </summary>
        /// <param name="format">The message.</param>
        /// <param name="args">The message arguments.</param>
        public void Debug(string format, params object[] args)
        {
            Log(InternalTraceLevel.Verbose, format, args);
        }

        private void Log(InternalTraceLevel level, string message)
        {
            if (TraceLevel >= level)
                WriteLog(level, message);
        }

        private void Log(InternalTraceLevel level, string format, params object[] args)
        {
            if (TraceLevel >= level)
                WriteLog(level, string.Format(format, args));
        }

        private void WriteLog(InternalTraceLevel level, string message)
        {
            TraceWriter.WriteLogEntry(this, level, message, EchoToConsole);
        }
    }
}
