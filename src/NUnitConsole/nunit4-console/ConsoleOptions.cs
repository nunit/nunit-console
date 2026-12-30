// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using NUnit.ConsoleRunner.Options;
using NUnit.TextDisplay;

namespace NUnit.ConsoleRunner
{
    /// <summary>
    /// <c>ConsoleOptions</c> encapsulates the option settings for
    /// the nunit4-console program. The class inherits from the Mono
    /// Options <see cref="OptionSet"/> class and provides a central location
    /// for defining and parsing options.
    /// </summary>
    internal class ConsoleOptions : OptionSet
    {
        private static readonly string CURRENT_DIRECTORY_ON_ENTRY = Directory.GetCurrentDirectory();
        private const string DEFAULT_TRACE_LEVEL = "Warning";
        private const string VALID_TFM_PATTERN =
            @"^(net[1-4]\d\d?|netcoreapp[2-3]\.\d|(net[5-9]|net\d\d)\.\d)$";

        /// <summary>
        /// An abstraction of the file system
        /// </summary>
        protected readonly IFileSystem _fileSystem;

        internal ConsoleOptions(IFileSystem fileSystem, params string[] args)
        {
            Guard.ArgumentNotNull(fileSystem);

            _fileSystem = fileSystem;

            ConfigureOptions();
            if (args is not null)
                Parse(args);

            ResultReporterSettings = new ResultReporterSettings()
            {
                OmitExplicitTests = OmitExplicitTests,
                OmitIgnoredTests = OmitIgnoredTests,
                OmitNotRunReport = OmitNotRunReport
            };
        }

        // Action to Perform

        public bool Explore { get; private set; }

        public bool ShowHelp { get; private set; }

        public bool ShowVersion { get; private set; }

        public bool ListExtensions { get; private set; }

        public bool ListResolutionStats { get; private set; }

        public List<string> EnableExtensions { get; private set; } = new List<string>();
        public List<string> DisableExtensions { get; private set; } = new List<string>();

        // Additional directories to be used to search for user extensions
        public List<string> ExtensionDirectories { get; } = new List<string>();

        // Select tests

        public IList<string> InputFiles { get; } = new List<string>();

        public IList<string> TestList { get; } = new List<string>();

        public IDictionary<string, string> TestParameters { get; } = new Dictionary<string, string>();

        public string? WhereClause { get; private set; }

        [MemberNotNullWhen(true, nameof(WhereClause))]
        public bool WhereClauseSpecified
        {
            get { return WhereClause is not null; }
        }

        public int TestRunTimeout { get; private set; } = -1;
        public int DefaultTestCaseTimeout { get; private set; } = -1;

        public int RandomSeed { get; private set; } = -1;
        public bool RandomSeedSpecified
        {
            get { return RandomSeed >= 0; }
        }

        public string? DefaultTestNamePattern { get; private set; }
        public int NumberOfTestWorkers { get; private set; } = -1;
        public bool NumberOfTestWorkersSpecified
        {
            get { return NumberOfTestWorkers >= 0; }
        }

        public bool StopOnError { get; private set; }

        public bool FailOnNoTests { get; private set; }

        public bool RunOnMainThread { get; private set; }

        public bool WaitBeforeExit { get; private set; }

        // Output Control

        public string? ConsoleEncoding { get; private set; }

        public bool NoHeader { get; private set; }

        public bool OmitIgnoredTests { get; private set; }
        public bool OmitExplicitTests { get; private set; }

        public bool OmitNotRunReport { get; private set; }

        public ResultReporterSettings ResultReporterSettings { get; private set; }

        public bool NoColor { get; private set; }

        public string? OutFile { get; private set; }

        [MemberNotNullWhen(true, nameof(OutFile))]
        public bool OutFileSpecified
        {
            get { return OutFile is not null; }
        }

        public string? DisplayTestLabels { get; private set; }

        private string? workDirectory = null;
        public string WorkDirectory
        {
            get { return workDirectory ?? CURRENT_DIRECTORY_ON_ENTRY; }
        }
        public bool WorkDirectorySpecified
        {
            get { return workDirectory is not null; }
        }

        private string? _explicitTraceLevel;

        public string InternalTraceLevel => _explicitTraceLevel ?? DEFAULT_TRACE_LEVEL;

        public bool InternalTraceLevelSpecified => _explicitTraceLevel is not null;

        private readonly List<OutputSpecification> resultOutputSpecifications = new List<OutputSpecification>();
        internal IList<OutputSpecification> ResultOutputSpecifications
        {
            get
            {
                if (NoResultSpecified)
                    return Array.Empty<OutputSpecification>();

                if (resultOutputSpecifications.Count == 0)
                    resultOutputSpecifications.Add(
                        new OutputSpecification("TestResult.xml", CURRENT_DIRECTORY_ON_ENTRY));

                return resultOutputSpecifications;
            }
        }

        public bool NoResultSpecified { get; private set; }

        internal IList<OutputSpecification> ExploreOutputSpecifications { get; } = new List<OutputSpecification>();

        public string? ActiveConfig { get; private set; }

        [MemberNotNullWhen(true, nameof(ActiveConfig))]
        public bool ActiveConfigSpecified
        {
            get { return ActiveConfig is not null; }
        }

        // How to Run Tests

        public string? RuntimeFramework { get; private set; }

        [MemberNotNullWhen(true, nameof(RuntimeFramework))]
        public bool RuntimeFrameworkSpecified
        {
            get { return RuntimeFramework is not null; }
        }

        public string? ConfigurationFile { get; private set; }

        public bool RunAsX86 { get; private set; }

        public bool RunInProcess { get; private set; }

        public bool DisposeRunners { get; private set; }

        public bool ShadowCopyFiles { get; private set; }

        public bool LoadUserProfile { get; private set; }

        public bool SkipNonTestAssemblies { get; private set; }

        private int _maxAgents = -1;
        public int MaxAgents
        {
            get { return _maxAgents; }
        }
        public bool MaxAgentsSpecified
        {
            get { return _maxAgents >= 0; }
        }

        public bool DebugTests { get; private set; }

        public bool DebugAgent { get; private set; }

        public bool DebugConsole { get; private set; }

        public bool PauseBeforeRun { get; private set; }

        public string? PrincipalPolicy { get; private set; }

        public IList<string> WarningMessages { get; } = new List<string>();

        public IList<string> ErrorMessages { get; } = new List<string>();

        private void ConfigureOptions()
        {
            var parser = new OptionParser(s => ErrorMessages.Add(s));

            // NOTE: The order in which patterns are added
            // determines the display order for the help.

            this.Add("test=", "Comma-separated list of {NAMES} of tests to run or explore. This option may be repeated.",
                v => ((List<string>)TestList).AddRange(TestNameParser.Parse(parser.RequiredValue(v, "--test"))));

            this.Add("testlist=", "File {PATH} containing a list of tests to run, one per line. This option may be repeated.",
                v =>
                {
                    string testListFile = parser.RequiredValue(v, "--testlist");

                    var fullTestListPath = ExpandToFullPath(testListFile);

                    if (!File.Exists(fullTestListPath))
                        ErrorMessages.Add("Unable to locate file: " + testListFile);
                    else
                    {
                        try
                        {
                            using (var rdr = new StreamReader(fullTestListPath))
                            {
                                while (!rdr.EndOfStream)
                                {
                                    var line = rdr.ReadLine()?.Trim();

                                    if (!string.IsNullOrEmpty(line) && line[0] != '#')
                                        ((List<string>)TestList).Add(line);
                                }
                            }
                        }
                        catch (IOException)
                        {
                            ErrorMessages.Add("Unable to read file: " + testListFile);
                        }
                    }
                });

            this.Add("where=", "Test selection {EXPRESSION} indicating what tests will be run. See note 1 below.",
                v => WhereClause = parser.RequiredValue(v, "--where"));

            this.Add("param|p=", "Followed by a key-value pair separated by an equals sign. Test code can access the value by name. This option may be repeated.",
                v =>
                {
                    var valuePair = parser.RequiredKeyValue(parser.RequiredValue(v, "--param"));
                    if (valuePair.HasValue)
                    {
                        TestParameters[valuePair.Value.Key] = valuePair.Value.Value;
                    }
                });

            this.Add("testRunTimeout=", "Set timeout for the entire test run in {MILLISECONDS}",
                v => TestRunTimeout = parser.RequiredInt(v, "--testRunTimeout"));

            this.Add("testCaseTimeout=", "Set default timeout for each test case in {MILLISECONDS}. May be overridden with TimeoutAttribute.",
                v => DefaultTestCaseTimeout = parser.RequiredInt(v, "--testCaseTimeout"));

            this.Add("seed=", "Set the random {SEED} used to generate test cases.",
                v => RandomSeed = parser.RequiredInt(v, "--seed"));

            this.Add("workers=", "Specify the {NUMBER} of worker threads to be used in running tests. If not specified, defaults to 2 or the number of processors, whichever is greater.",
                v => NumberOfTestWorkers = parser.RequiredInt(v, "--workers"));

            this.Add("stoponerror", "Stop run immediately upon any test failure or error.",
                v => StopOnError = !string.IsNullOrEmpty(v));

            this.Add("fail-on-no-tests", "Return an error code if --test, --testlist or --where selects no tests, or if any test named by --test or --testlist isn't found. Without it, only a warning is given. Ignored by --explore.",
                v => FailOnNoTests = !string.IsNullOrEmpty(v));

            this.Add("mainthread", "Run tests on themain thread.",
                v => RunOnMainThread = !string.IsNullOrEmpty(v));

            this.Add("wait", "Wait for input before closing console window.",
                v => WaitBeforeExit = !string.IsNullOrEmpty(v));

            // Output Control
            this.Add("work=", "{PATH} of the directory to use for output files. If not specified, defaults to the current directory.",
                v => workDirectory = parser.RequiredValue(v, "--work"));

            this.Add("output|out=", "File {PATH} to contain text output from the tests.",
                v => OutFile = parser.RequiredValue(v, "--output"));

            this.Add("result=", "An output {SPEC} for saving the test results.\nThis option may be repeated. See note 2.",
                v =>
                {
                    var spec = parser.ResolveOutputSpecification(parser.RequiredValue(v, "--resultxml"), resultOutputSpecifications, _fileSystem, CURRENT_DIRECTORY_ON_ENTRY);
                    if (spec is not null)
                        resultOutputSpecifications.Add(spec);
                });

            this.Add("explore:", "Display or save test info rather than running tests. Optionally provide an output {SPEC} for saving the test info. This option may be repeated. See note 2.", v =>
            {
                Explore = true;
                var spec = parser.ResolveOutputSpecification(v, ExploreOutputSpecifications, _fileSystem, CURRENT_DIRECTORY_ON_ENTRY);
                if (spec is not null)
                    ExploreOutputSpecifications.Add(spec);
            });

            this.Add("noresult", "Don't save any test results.",
                v => NoResultSpecified = !string.IsNullOrEmpty(v));

            this.Add("labels=", "Specify whether to write test case names to the output. Values: Off (Default), On, OnOutput, Before, After, BeforeAndAfter. On is currently an alias for OnOutput, but is subject to change.",
                v => DisplayTestLabels = parser.RequiredValue(v, "--labels", "Off", "On", "OnOutput", "Before", "After", "BeforeAndAfter"));

            this.Add("extensionDirectory=", "Specifies an additional directory to be examined for extensions. May be repeated.", v =>
            {
                string dir = parser.RequiredValue(v, "--extensionDirectory");
                if (!string.IsNullOrEmpty(dir))
                    ExtensionDirectories.Add(dir);
            });

            this.Add("test-name-format=", "Non-standard naming pattern to use in generating test names.",
                v => DefaultTestNamePattern = parser.RequiredValue(v, "--test-name-format"));

            this.Add("trace=", "Set internal trace {LEVEL}.\nValues: Off, Error, Warning, Info, Verbose (Debug)",
                v => _explicitTraceLevel = parser.RequiredValue(v, "--trace", "Off", "Error", "Warning", "Info", "Verbose", "Debug"));

            this.Add("enable=", "Enables the specified extension. May be repeated.", v =>
            {
                string extension = parser.RequiredValue(v, "--enable");
                if (!string.IsNullOrEmpty(extension))
                    EnableExtensions.Add(extension);
            });

            this.Add("disable=", "Disables the specified extension. May be repeated.", v =>
            {
                string extension = parser.RequiredValue(v, "--disable");
                if (!string.IsNullOrEmpty(extension))
                    DisableExtensions.Add(extension);
            });

            this.Add("noheader|noh", "Suppress display of program information at start of run.",
                v => NoHeader = !string.IsNullOrEmpty(v));

            this.Add("omitignored", "Suppress listing of tests not run because they were ignored.",
                v => OmitIgnoredTests = !string.IsNullOrEmpty(v));

            this.Add("omitexplicit", "Suppress listing of tests not run because they are explicit.",
                v => OmitExplicitTests = !string.IsNullOrEmpty(v));

            this.Add("omitnotrunreport", "Suppress the entire report of tests not run.",
                v => OmitNotRunReport = !string.IsNullOrEmpty(v));

            this.Add("nocolor|noc", "Displays console output without color.",
                v => NoColor = !string.IsNullOrEmpty(v));

            this.Add("help|h", "Display this message and exit.",
                v => ShowHelp = !string.IsNullOrEmpty(v));

            this.Add("version|V", "Display the header and exit.",
                v => ShowVersion = !string.IsNullOrEmpty(v));

            this.Add("encoding=", "Specifies the encoding to use for Console standard output, for example utf-8, ascii, unicode.",
                v => ConsoleEncoding = parser.RequiredValue(v, "--encoding"));

            // Default
            this.Add("<>", v =>
            {
                if (v.StartsWith('-') || v.StartsWith('/') && Path.DirectorySeparatorChar != '/')
                    ErrorMessages.Add("Invalid argument: " + v);
                else
                    InputFiles.Add(v);
            });

            this.Add("config=", "{NAME} of a project configuration to load (e.g.: Debug).",
                v => ActiveConfig = parser.RequiredValue(v, "--config"));

            this.Add("configfile=", "{NAME} of configuration file to use for this run.",
                v => ConfigurationFile = parser.RequiredValue(v, "--configfile"));

            // How to Run Tests
            this.Add("framework=", "{FRAMEWORK} target runtime to use for tests in the form of a TFM, e.g. net462, netcoreapp3.1, net8.0. If not specified, tests will run using the target runtime for which they were compiled, if available, or the best installed version, if not.",
                v =>
                {
                    var tfm = parser.RequiredValue(v, "--framework");
                    if (!Regex.IsMatch(tfm, VALID_TFM_PATTERN))
                        ErrorMessages.Add("Invalid framework: " + tfm);
                    else
                        RuntimeFramework = tfm;
                });

            this.Add("x86", "Run tests in an x86 process on 64 bit systems",
                v => RunAsX86 = !string.IsNullOrEmpty(v));

            this.Add("inprocess", "Run tests in the console process, using the in-process agent, rather than in a separate agent process.",
                v => RunInProcess = !string.IsNullOrEmpty(v));

            // Obsolete: the engine now always disposes its runners. Remove in 5.0.
            this.Add("dispose-runners", "Obsolete, and has no effect: test runners are always disposed after use.",
                v => DisposeRunners = !string.IsNullOrEmpty(v));

            this.Add("shadowcopy", "Shadow copy test files",
                v => ShadowCopyFiles = !string.IsNullOrEmpty(v));

            this.Add("loaduserprofile", "Load user profile in test runner processes",
                v => LoadUserProfile = !string.IsNullOrEmpty(v));

            this.Add("skipnontestassemblies", "Skip any non-test assemblies specified, without error.",
                v => SkipNonTestAssemblies = !string.IsNullOrEmpty(v));

            this.Add("agents=", "Specify the maximum {NUMBER} of test assembly agents to run at one time. If not specified, the number of assemblies run at one time is limited to the number of processors. See note below.",
                v => _maxAgents = parser.RequiredInt(v, "--agents"));

            this.Add("debug", "Launch debugger to debug tests.",
                v => DebugTests = !string.IsNullOrEmpty(v));

            this.Add("pause", "Pause before running to allow attaching a debugger.",
                v => PauseBeforeRun = !string.IsNullOrEmpty(v));

            this.Add("list-extensions", "List all extension points and the extensions for each.",
                v => ListExtensions = !string.IsNullOrEmpty(v));

            this.Add("list-resolution-stats", "Display usage of each ResolutionStrategy in loading .NET Core assemblies.",
                v => ListResolutionStats = !string.IsNullOrEmpty(v));

            this.Add("set-principal-policy=", "Set PrincipalPolicy for the test domain.",
                v => PrincipalPolicy = parser.RequiredValue(v, "--set-principal-policy", "UnauthenticatedPrincipal", "NoPrincipal", "WindowsPrincipal"));

            this.Add("debug-agent", "Launch debugger in nunit-agent when it starts.",
                v => DebugAgent = !string.IsNullOrEmpty(v), hidden: true);
            this.Add("debug-console", "Launch debugger in nunit-console when it starts.",
                v => DebugConsole = !string.IsNullOrEmpty(v), hidden: true);
        }

        private int _nesting = 0;

        public IEnumerable<string> PreParse(IEnumerable<string> args)
        {
            Guard.ArgumentNotNull(args);

            if (++_nesting > 3)
            {
                ErrorMessages.Add("Arguments file nesting exceeds maximum depth of 3.");
                --_nesting;
                return args;
            }

            var listArgs = new List<string>();

            foreach (var arg in args)
            {
                if (arg.Length == 0 || arg[0] != '@')
                {
                    listArgs.Add(arg);
                    continue;
                }

                var filename = arg.Substring(1);
                if (string.IsNullOrEmpty(filename))
                {
                    ErrorMessages.Add("You must include a file name after @.");
                    continue;
                }

                if (!_fileSystem.FileExists(filename))
                {
                    ErrorMessages.Add("The file \"" + filename + "\" was not found.");
                    continue;
                }

                try
                {
                    listArgs.AddRange(PreParse(GetArgsFromFile(filename)));
                }
                catch (IOException ex)
                {
                    ErrorMessages.Add("Error reading \"" + filename + "\": " + ex.Message);
                }
            }

            --_nesting;
            return listArgs;
        }

        private static readonly Regex ArgsRegex = new Regex(@"\G(""((""""|[^""])+)""|(\S+)) *", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        // Get args from a string of args
        internal static IEnumerable<string> GetArgs(string commandLine)
        {
            var ms = ArgsRegex.Matches(commandLine);
            foreach (Match m in ms)
                yield return Regex.Replace(m.Groups[2].Success ? m.Groups[2].Value : m.Groups[4].Value, @"""""", @"""");
        }

        // Get args from an included file
        private IEnumerable<string> GetArgsFromFile(string filename)
        {
            var sb = new StringBuilder();

            foreach (var line in _fileSystem.ReadLines(filename))
            {
                if (!string.IsNullOrEmpty(line) && line[0] != '#' && line.Trim().Length > 0)
                {
                    if (sb.Length > 0)
                        sb.Append(' ');
                    sb.Append(line);
                }
            }

            return GetArgs(sb.ToString());
        }

        private static string? ExpandToFullPath(string path)
        {
            if (path is null)
                return null;

            return Path.GetFullPath(path);
        }
    }
}
