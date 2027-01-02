// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using NUnit.Common;
using NUnit.ConsoleRunner.Options;
using NUnit.ConsoleRunner.Utilities;
using NUnit.Engine;
using NUnit.Engine.Extensibility;
using NUnit.TextDisplay;
using TestCentric.Metadata;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using System.Runtime.CompilerServices;

namespace NUnit.ConsoleRunner
{
    /// <summary>
    /// ConsoleRunner provides the nunit4-console text-based
    /// user interface, running the tests and reporting the results.
    /// </summary>
    public class ConsoleRunner
    {
        private static readonly Logger log = InternalTrace.GetLogger(typeof(ConsoleRunner));

        private static readonly char[] PathSeparator = [Path.PathSeparator];

        // Some operating systems truncate the return code to 8 bits, which
        // only allows us a maximum of 127 in the positive range. We limit
        // ourselves so as to stay in that range.
        private const int MAXIMUM_RETURN_CODE_ALLOWED = 100; // In case we are running on Unix

        private const string EVENT_LISTENER_EXTENSION_PATH = "/NUnit/Engine/TypeExtensions/ITestEventListener";
        private const string TEAMCITY_EVENT_LISTENER = "NUnit.Engine.Listeners.TeamCityEventListener";

        private const string INDENT4 = "    ";
        private const string INDENT6 = "      ";
        private const string INDENT8 = "        ";
        private const string INDENT10 = "          ";

        public static readonly int OK = 0;
        public static readonly int INVALID_ARG = -1;
        public static readonly int INVALID_ASSEMBLY = -2;
        //public static readonly int FIXTURE_NOT_FOUND = -3;    //No longer in use
        public static readonly int INVALID_TEST_FIXTURE = -4;
        //public static readonly int UNLOAD_ERROR = -5;         //No longer in use
        /// <summary>A test run exceeded the timeout specified for the entire run.</summary>
        public static readonly int TEST_RUN_TIMEOUT = -6;
        /// <summary>The filter selected no tests, or a named test wasn't found, and --fail-on-no-tests was used.</summary>
        public static readonly int NO_TESTS_SELECTED = -7;
        public static readonly int UNEXPECTED_ERROR = -100;

        private readonly ITestEngine _engine;
        private readonly ConsoleOptions _options;
        private readonly IResultService _resultService;
        private readonly ITestFilterService _filterService;
        private readonly IExtensionService _extensionService;
        private readonly IAvailableRuntimes _availableRuntimes;

        private readonly ExtendedTextWriter _outWriter;

        private readonly string _workDirectory;

        internal ConsoleRunner(ITestEngine engine, ConsoleOptions options, ExtendedTextWriter writer)
        {
            Guard.ArgumentNotNull(_engine = engine);
            Guard.ArgumentNotNull(_options = options);
            Guard.ArgumentNotNull(_outWriter = writer);

            // NOTE: Accessing Services triggers the engine to initialize all services,
            // which installs extensions, including those in the engine's ExtensionDirectories.
            // Program adds the --extensionDirectory values to those before initializing it.
            _extensionService = _engine.Services.GetService<IExtensionService>();
            Guard.OperationValid(_extensionService is not null, "Internal Error: ExtensionService was not found");

            _resultService = _engine.Services.GetService<IResultService>();
            Guard.OperationValid(_resultService is not null, "Internal Error: ResultService was not found");

            _filterService = _engine.Services.GetService<ITestFilterService>();
            Guard.OperationValid(_filterService is not null, "Internal Error: TestFilterService was not found");

            _availableRuntimes = _engine.Services.GetService<IAvailableRuntimes>();
            Guard.OperationValid(_availableRuntimes is not null, "Internal Error: AvailableRuntimes was not found");

            _workDirectory = options.WorkDirectory ?? Directory.GetCurrentDirectory();

            if (!Directory.Exists(_workDirectory))
                Directory.CreateDirectory(_workDirectory);

            // Attempt to enable extensions as requested by the user
            foreach (string typeName in options.EnableExtensions)
            {
                // Throw if requested extension is not installed
                if (!IsExtensionInstalled(typeName))
                    throw new RequiredExtensionException(typeName);

                EnableExtension(typeName);
                Console.WriteLine($"Enabled extension {typeName}");
            }

            // Also enable TeamCity extension under TeamCity, if it is installed
            if (RunningUnderTeamCity && IsExtensionInstalled(TEAMCITY_EVENT_LISTENER))
                EnableExtension(TEAMCITY_EVENT_LISTENER);

            // Disable extensions as requested by the user. Every name is passed on, since
            // the console can't always list the extensions agents host: it needs an installed
            // agent that its own runtime can load. Names that match no extension are ignored.
            foreach (string typeName in options.DisableExtensions)
                DisableExtension(typeName);

            // The list is a snapshot, so list again to show what was enabled or disabled.
            _extensionList = null;
        }

        private static bool RunningUnderTeamCity =>
            !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("TEAMCITY_PROJECT_NAME"));

        private bool IsExtensionInstalled(string typeName)
        {
            foreach (var node in ExtensionList.Extensions)
                if (node.TypeName == typeName)
                    return true;

            return false;
        }

        // The extensions the console lists, including those hosted by agents.
        // Building it searches for extensions again, so it is built only when needed.
        private ExtensionListing ExtensionList => _extensionList ??=
            new ExtensionListing(_extensionService, _engine.ExtensionDirectories, _enabledExtensions, _disabledExtensions);

        private ExtensionListing? _extensionList;

        // The requests made to the engine, which passes them to agents. The
        // listing applies them in the same way to the extensions agents host.
        private readonly List<string> _enabledExtensions = new List<string>();
        private readonly List<string> _disabledExtensions = new List<string>();

        private void EnableExtension(string name)
        {
            _extensionService.EnableExtension(name, true);
            _enabledExtensions.Add(name);
        }

        private void DisableExtension(string name)
        {
            _extensionService.EnableExtension(name, false);
            _disabledExtensions.Add(name);
        }

        /// <summary>
        /// Executes tests according to the provided command-line options.
        /// </summary>
        public int Execute()
        {
            // Some options may be valid but require specific features
            // of the engine to be present. We check for that here.
            if (!VerifyEngineSupport(_options))
                return INVALID_ARG;

            DisplayRuntimeEnvironment(_outWriter);

            if (_options.ListExtensions)
                DisplayExtensionList();

            if (_options.InputFiles.Count == 0)
            {
                if (!_options.ListExtensions)
                    using (new ColorConsole(ColorStyle.Error))
                        Console.Error.WriteLine("Error: no inputs specified");
                return ConsoleRunner.OK;
            }

            DisplayTestFiles();

            TestPackage package = MakeTestPackage(_options);

            // We display the filters at this point so  that any exception message
            // thrown by CreateTestFilter will be understandable.
            DisplayTestFilters();

            TestFilter filter = CreateTestFilter(_options);

            return _options.Explore
                ? ExploreTests(package, filter)
                : RunTests(package, filter);
        }

        private void DisplayTestFiles()
        {
            _outWriter.WriteLine(ColorStyle.SectionHeader, "Test Files");
            foreach (string file in _options.InputFiles)
                _outWriter.WriteLine(ColorStyle.Default, INDENT4 + Path.GetFullPath(file));
            _outWriter.WriteLine();
        }

        private int ExploreTests(TestPackage package, TestFilter filter)
        {
            using (var runner = _engine.GetRunner(package))
            {
                XmlNode result = runner.Explore(filter);

                if (_options.ExploreOutputSpecifications.Count == 0)
                {
                    _outWriter.WriteLine(ColorStyle.SectionHeader, "Test Cases");
                    _resultService.GetResultWriter("cases", null).WriteResultFile(result, Console.Out);
                }
                else
                {
                    foreach (OutputSpecification spec in _options.ExploreOutputSpecifications)
                    {
                        _resultService.GetResultWriter(spec.Format, spec.Transform).WriteResultFile(result, spec.OutputPath);
                        _outWriter.WriteLine("Results ({0}) saved as {1}", spec.Format, spec.OutputPath);
                    }
                }

                if (_options.ListResolutionStats)
                    DisplayResolutionStats(result);

                // Report tests the framework could not build, such as test cases whose source threw.
                // They go to stderr so that stdout remains a usable list of test cases.
                int returnCode;
                if (_options.NoColor)
                    returnCode = ReportNotRunnableTests(result, Console.Error);
                else
                    using (new ColorConsole(ColorStyle.Error))
                        returnCode = ReportNotRunnableTests(result, Console.Error);

                // An empty list is a valid answer when exploring, so this never changes the return code.
                if (returnCode == ConsoleRunner.OK)
                    foreach (string warning in FindUnselectedTests(result, _options))
                        if (_options.NoColor)
                            Console.Error.WriteLine(warning);
                        else
                            using (new ColorConsole(ColorStyle.Warning))
                                Console.Error.WriteLine(warning);

                return returnCode;
            }
        }

        /// <summary>
        /// Returns a warning if the filter options selected no tests in the whole package, and one
        /// for each test named by --test or --testlist that selected nothing. A name may be that
        /// of a suite, such as a fixture or namespace. A where clause can't be checked in parts.
        /// </summary>
        /// <param name="result">The result of running or exploring the tests.</param>
        /// <param name="options">The options used to create the filter.</param>
        internal static IList<string> FindUnselectedTests(XmlNode result, ConsoleOptions options)
        {
            var warnings = new List<string>();

            if (options.TestList.Count == 0 && !options.WhereClauseSpecified)
                return warnings;

            if (result.SelectSingleNode(".//test-case") is null)
                warnings.Add("Warning: No tests were selected by the test filters.");

            if (options.TestList.Count > 0)
            {
                var found = new HashSet<string>();
                foreach (XmlNode node in result.SelectNodes(".//test-case | .//test-suite")!)
                {
                    var fullName = node.GetAttribute("fullname");
                    if (fullName is not null)
                        found.Add(fullName);
                }

                foreach (string testName in options.TestList.Distinct())
                    if (!found.Contains(testName))
                        warnings.Add($"Warning: No tests were selected for name '{testName}'.");
            }

            return warnings;
        }

        /// <summary>
        /// Writes the tests in an explore result that the framework marked NotRunnable, with their
        /// reason and any stack trace, and returns the code a run of the same tests would return.
        /// </summary>
        internal static int ReportNotRunnableTests(XmlNode exploreResult, TextWriter writer)
        {
            var notRunnable = new List<XmlNode>();
            CollectNotRunnable(exploreResult, notRunnable);

            if (notRunnable.Count == 0)
                return ConsoleRunner.OK;

            writer.WriteLine();
            writer.WriteLine("Tests Not Runnable");

            int index = 0;
            foreach (XmlNode node in notRunnable)
            {
                writer.WriteLine($"{INDENT4}{++index}) {node.GetAttribute("fullname") ?? node.GetAttribute("name")}");

                var reason = GetProperty(node, "_SKIPREASON");
                if (!string.IsNullOrEmpty(reason))
                    writer.WriteLine(INDENT6 + reason);

                var stackTrace = GetProperty(node, "_PROVIDERSTACKTRACE");
                if (!string.IsNullOrEmpty(stackTrace))
                    foreach (var line in stackTrace!.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
                        writer.WriteLine(INDENT6 + line.TrimEnd());
            }

            writer.WriteLine();

            // Use the same codes as a run, where these tests are reported as invalid.
            if (notRunnable.Any(n => IsSuiteOfType(n, "Assembly")))
                return ConsoleRunner.INVALID_ASSEMBLY;

            if (notRunnable.Any(n => IsSuiteOfType(n, "TestFixture", "ParameterizedFixture", "GenericFixture", "SetUpFixture")))
                return ConsoleRunner.INVALID_TEST_FIXTURE;

            return Math.Min(notRunnable.Count, MAXIMUM_RETURN_CODE_ALLOWED);
        }

        // Collects the outermost NotRunnable nodes: the tests below one are not runnable either,
        // and listing them separately would only repeat the same reason.
        private static void CollectNotRunnable(XmlNode node, List<XmlNode> found)
        {
            if ((node.Name == "test-case" || node.Name == "test-suite") && node.GetAttribute("runstate") == "NotRunnable")
            {
                found.Add(node);
                return;
            }

            foreach (XmlNode child in node.ChildNodes)
                if (child.NodeType == XmlNodeType.Element)
                    CollectNotRunnable(child, found);
        }

        private static bool IsSuiteOfType(XmlNode node, params string[] types) =>
            node.Name == "test-suite" && types.Contains(node.GetAttribute("type"));

        private static string? GetProperty(XmlNode node, string name) =>
            node.SelectSingleNode($"properties/property[@name='{name}']")?.GetAttribute("value");

        private int RunTests(TestPackage package, TestFilter filter)
        {
            var writer = new ColorConsoleWriter(!_options.NoColor);

            foreach (var spec in _options.ResultOutputSpecifications)
            {
                var outputPath = Path.Combine(_workDirectory, spec.OutputPath);

                IResultWriter resultWriter;

                try
                {
                    resultWriter = GetResultWriter(spec);
                    log.Debug($"Got ResultWriter {resultWriter}");
                }
                catch (Exception ex)
                {
                    throw new NUnitEngineException($"Error encountered in resolving output specification: {spec}", ex);
                }

                try
                {
                    var outputDirectory = Path.GetDirectoryName(outputPath)!;
                    Directory.CreateDirectory(outputDirectory);
                }
                catch (Exception ex)
                {
                    writer.WriteLine(ColorStyle.Error, String.Format(
                        "The directory in --result {0} could not be created",
                        spec.OutputPath));
                    writer.WriteLine(ColorStyle.Error, ExceptionHelper.BuildMessage(ex));
                    return ConsoleRunner.UNEXPECTED_ERROR;
                }

                try
                {
                    resultWriter.CheckWritability(outputPath);
                }
                catch (Exception ex)
                {
                    throw new NUnitEngineException(
                        String.Format(
                            "The path specified in --result {0} could not be written to",
                            spec.OutputPath), ex);
                }
            }

            var labels = _options.DisplayTestLabels is not null
                ? _options.DisplayTestLabels.ToUpperInvariant()
                : "ON";

            XmlNode? result = null;
            NUnitEngineUnloadException? unloadException = null;
            NUnitEngineException? engineException = null;

            try
            {
                using (new SaveConsoleOutput())
                using (ITestRunner runner = _engine.GetRunner(package))
                using (var output = CreateOutputWriter())
                {
                    var eventHandler = new TestEventHandler(output, labels);

                    result = runner.Run(eventHandler, filter);
                }
            }
            catch (NUnitEngineUnloadException ex)
            {
                unloadException = ex;
            }
            catch (NUnitEngineException ex)
            {
                engineException = ex;
            }

            if (result is not null)
            {
                var summary = new ResultSummary(result);
                var settings = _options.ResultReporterSettings;

                new ResultReporter(settings).ReportResults(summary, writer);

                foreach (var spec in _options.ResultOutputSpecifications)
                {
                    var outputPath = Path.Combine(_workDirectory, spec.OutputPath);
                    GetResultWriter(spec).WriteResultFile(result, outputPath);
                    writer.WriteLine("Results ({0}) saved as {1}", spec.Format, spec.OutputPath);
                }

                if (_options.ListResolutionStats)
                    DisplayResolutionStats(result);

                if (engineException is not null)
                {
                    writer.WriteLine(ColorStyle.Error, Environment.NewLine + ExceptionHelper.BuildMessage(engineException));
                    return ConsoleRunner.UNEXPECTED_ERROR;
                }

                if (unloadException is not null)
                {
                    writer.WriteLine(ColorStyle.Warning, Environment.NewLine + ExceptionHelper.BuildMessage(unloadException));
                }

                // A timed-out run has incomplete results, even if some tests failed.
                if (result.GetAttribute("timed-out") == "true")
                    return ConsoleRunner.TEST_RUN_TIMEOUT;

                if (summary.UnexpectedError)
                    return ConsoleRunner.UNEXPECTED_ERROR;

                if (summary.InvalidAssemblies > 0)
                    return ConsoleRunner.INVALID_ASSEMBLY;

                if (summary.InvalidTestFixtures > 0)
                    return ConsoleRunner.INVALID_TEST_FIXTURE;

                var failureCount = summary.FailureCount + summary.ErrorCount + summary.InvalidCount;

                // A run that --stoponerror ended early may not include all the selected tests.
                if (failureCount == 0 || !_options.StopOnError)
                {
                    var warnings = FindUnselectedTests(result, _options);
                    foreach (string warning in warnings)
                        writer.WriteLine(ColorStyle.Warning, warning);

                    if (failureCount == 0 && warnings.Count > 0 && _options.FailOnNoTests)
                        return ConsoleRunner.NO_TESTS_SELECTED;
                }

                return Math.Min(failureCount, MAXIMUM_RETURN_CODE_ALLOWED);
            }

            // If we got here, it's because we had an exception, but check anyway
            if (engineException is not null)
            {
                writer.WriteLine(ColorStyle.Error, ExceptionHelper.BuildMessage(engineException));
                writer.WriteLine();
                writer.WriteLine(ColorStyle.Error, ExceptionHelper.BuildMessageAndStackTrace(engineException));
            }

            return ConsoleRunner.UNEXPECTED_ERROR;
        }

        private static void DisplayRuntimeEnvironment(ExtendedTextWriter OutWriter)
        {
            OutWriter.WriteLine(ColorStyle.SectionHeader, "Runtime Environment");
            OutWriter.WriteLabelLine(INDENT4 + "OS Version: ", GetOSVersion());
#if NETFRAMEWORK
            OutWriter.WriteLabelLine(INDENT4 + "Runtime: ", ".NET Framework CLR v" + Environment.Version.ToString());
#else
            OutWriter.WriteLabelLine(INDENT4 + "Runtime: ", RuntimeInformation.FrameworkDescription);
#endif

            OutWriter.WriteLine();
        }

#if NETFRAMEWORK
        [DllImport("libc")]
        private static extern int uname(IntPtr buf);

        private static string GetOSVersion()
        {
            OperatingSystem os = Environment.OSVersion;
            string osString = os.ToString();
            if (os.Platform == PlatformID.Unix)
            {
                IntPtr buf = Marshal.AllocHGlobal(8192);
                if (uname(buf) == 0)
                {
                    var unixVariant = Marshal.PtrToStringAnsi(buf);
                    if (string.Equals(unixVariant, "Darwin"))
                        unixVariant = "MacOSX";

                    osString = string.Format("{0} {1} {2}", unixVariant, os.Version, os.ServicePack);
                }
                Marshal.FreeHGlobal(buf);
            }
            return osString;
        }
#else
        private static string GetOSVersion()
        {
            return RuntimeInformation.OSDescription;
        }
#endif

        private void DisplayExtensionList()
        {
            if (_options.ExtensionDirectories.Count > 0)
            {
                _outWriter.WriteLine(ColorStyle.SectionHeader, "User Extension Directories");
                foreach (var dir in _options.ExtensionDirectories)
                    _outWriter.WriteLine($"  {Path.GetFullPath(dir)}");
                _outWriter.WriteLine();
            }

            _outWriter.WriteLine(ColorStyle.SectionHeader, "Installed Extensions");

            foreach (var ep in ExtensionList.ExtensionPoints)
            {
                _outWriter.WriteLabelLine(INDENT4 + "Extension Point: ", ep.Path);
                foreach (var node in ep.Extensions)
                    DisplayExtension(node);
            }

            var unknownExtensions = ExtensionList.Extensions.Where(n => n.Status == ExtensionInfoStatus.Unknown).ToList();
            if (unknownExtensions.Count > 0)
            {
                _outWriter.WriteLine();
                _outWriter.WriteLine(ColorStyle.Label, "Unknown Extensions");
                _outWriter.WriteLine(INDENT4 + "Extensions not matching any known ExtensionPoint");
                foreach (var node in unknownExtensions)
                    DisplayExtension(node);
            }

            _outWriter.WriteLine();
        }

        private void DisplayExtension(ExtensionInfo extension)
        {
            var extensionInfo = $"{extension.TypeName} {extension.AssemblyVersion}";
            _outWriter.WriteLabelLine(INDENT6 + "Extension: ", extensionInfo);

            _outWriter.Write(INDENT8 + "Status: ");
            _outWriter.WriteLine(ColorStyle.Value, $"{extension.Status}, {(extension.Enabled ? "Enabled" : "Disabled")}");

            if (extension.Status == ExtensionInfoStatus.Error && !string.IsNullOrEmpty(extension.Error))
            {
                _outWriter.Write(INDENT8 + "Error: ");
                _outWriter.WriteLine(ColorStyle.Value, extension.Error);
            }

            _outWriter.Write(INDENT8 + "Runtime: ");
            _outWriter.WriteLine(ColorStyle.Value, extension.AssemblyTargetFramework?.ToString() ?? "Unknown");

            _outWriter.Write(INDENT8 + "Path: ");
            _outWriter.WriteLine(ColorStyle.Value, extension.AssemblyPath);

            if (extension.Properties.Count > 0)
            {
                _outWriter.WriteLine(INDENT8 + "Properties -");

                foreach (var prop in extension.Properties)
                {
                    _outWriter.Write(INDENT10 + prop.Key + ":");
                    foreach (var val in prop.Value)
                        _outWriter.Write(ColorStyle.Value, " " + val);
                    _outWriter.WriteLine();
                }
            }
        }

        private void DisplayTestFilters()
        {
            if (_options.TestList.Count > 0 || _options.WhereClauseSpecified)
            {
                _outWriter.WriteLine(ColorStyle.SectionHeader, "Test Filters");

                if (_options.TestList.Count > 0)
                    foreach (string testName in _options.TestList)
                        _outWriter.WriteLabelLine(INDENT4 + "Test: ", testName);

                if (_options.WhereClauseSpecified)
                    _outWriter.WriteLabelLine(INDENT4 + "Where: ", _options.WhereClause.Trim());

                _outWriter.WriteLine();
            }
        }

        private void DisplayResolutionStats(XmlNode result)
        {
            _outWriter.WriteLine();
            _outWriter.WriteLine(ColorStyle.SectionHeader, "Assembly Resolution Statistics");

            var assemblies = result.SelectNodes("//test-suite[@type='Assembly']");
            if (assemblies is not null)
                foreach (XmlNode assembly in assemblies)
                {
                    var name = assembly.GetAttribute("name");
                    _outWriter.WriteLine($"  {name}");
                    var resolvers = assembly.SelectNodes("resolver-stats/resolver");
                    if (resolvers is not null && resolvers.Count > 0)
                        foreach (XmlNode resolver in resolvers)
                        {
                            var strategy = resolver.GetAttribute("name")!.PadRight(36);
                            var calls = resolver.GetAttribute("calls");
                            var resolved = resolver.GetAttribute("resolved");
                            _outWriter.WriteLine($"    {strategy} Calls: {calls}, Resolved: {resolved}");
                        }
                    else
                        _outWriter.WriteLine(ColorStyle.Failure, "    Not Available");
                }
        }

        private ExtendedTextWriter CreateOutputWriter()
        {
            if (_options.OutFileSpecified)
            {
                var outStreamWriter = new StreamWriter(Path.Combine(_workDirectory, _options.OutFile));
                outStreamWriter.AutoFlush = true;

                return new ExtendedTextWrapper(outStreamWriter);
            }

            return _outWriter;
        }

        private IResultWriter GetResultWriter(OutputSpecification spec)
        {
            return _resultService.GetResultWriter(spec.Format, spec.Transform);
        }

        internal static TestPackage MakeTestPackage(ConsoleOptions options)
        {
            TestPackage package = new TestPackage(options.InputFiles);

            if (options.RuntimeFrameworkSpecified)
            {
                // Temporarily use both settings until RuntimeFramework is retired
                package.AddSetting(SettingDefinitions.RequestedRuntimeFramework.WithValue(options.RuntimeFramework), true);
                package.AddSetting(SettingDefinitions.RequestedFrameworkName.WithValue(options.RuntimeFramework), true);
            }

            if (options.RunAsX86)
                package.AddSetting(SettingDefinitions.RunAsX86.WithValue(true), true);

            if (options.RunInProcess)
                package.AddSetting(SettingDefinitions.RequestedAgentType.WithValue(nameof(TestAgentType.InProcess)), true);

            if (options.ShadowCopyFiles)
                package.AddSetting(SettingDefinitions.ShadowCopyFiles.WithValue(true), true);

            if (options.LoadUserProfile)
                package.AddSetting(SettingDefinitions.LoadUserProfile.WithValue(true), true);

            if (options.SkipNonTestAssemblies)
                package.AddSetting(SettingDefinitions.SkipNonTestAssemblies.WithValue(true), true);

            if (options.TestRunTimeout > 0)
                package.AddSetting(SettingDefinitions.TestRunTimeout.WithValue(options.TestRunTimeout), true);
            if (options.DefaultTestCaseTimeout >= 0)
                package.AddSetting(SettingDefinitions.DefaultTimeout.WithValue(options.DefaultTestCaseTimeout), true);

            if (options.InternalTraceLevelSpecified)
                package.AddSetting(SettingDefinitions.InternalTraceLevel.WithValue(options.InternalTraceLevel), true);

            if (options.ActiveConfigSpecified)
                package.AddSetting(SettingDefinitions.ActiveConfig.WithValue(options.ActiveConfig), true);

            // Always add work directory, in case current directory is changed
            var workDirectory = options.WorkDirectory ?? Directory.GetCurrentDirectory();
            package.AddSetting(SettingDefinitions.WorkDirectory.WithValue(workDirectory), true);

            if (options.StopOnError)
                package.AddSetting(SettingDefinitions.StopOnError.WithValue(true), true);

            if (options.RunOnMainThread)
                package.AddSetting(SettingDefinitions.RunOnMainThread.WithValue(true), true);

            if (options.MaxAgentsSpecified)
                package.AddSetting(SettingDefinitions.MaxAgents.WithValue(options.MaxAgents), true);

            if (options.NumberOfTestWorkersSpecified)
                package.AddSetting(SettingDefinitions.NumberOfTestWorkers.WithValue(options.NumberOfTestWorkers), true);

            if (options.RandomSeedSpecified)
                package.AddSetting(SettingDefinitions.RandomSeed.WithValue(options.RandomSeed), true);

            if (options.DebugTests)
            {
                package.AddSetting(SettingDefinitions.DebugTests.WithValue(true), true);

                if (!options.NumberOfTestWorkersSpecified)
                    package.AddSetting(SettingDefinitions.NumberOfTestWorkers.WithValue(0), true);
            }

            if (options.PauseBeforeRun)
                package.AddSetting(SettingDefinitions.PauseBeforeRun.WithValue(true), true);

            if (options.PrincipalPolicy is not null)
                package.AddSetting(SettingDefinitions.PrincipalPolicy.WithValue(options.PrincipalPolicy), true);

            if (options.DebugAgent)
                package.AddSetting(SettingDefinitions.DebugAgent.WithValue(true), true);
            if (options.DebugConsole)
                package.AddSetting(SettingDefinitions.DebugConsole.WithValue(true), true);

            //foreach (KeyValuePair<string, object> entry in package.Settings)
            //    if (!(entry.Value is string || entry.Value is int || entry.Value is bool))
            //        throw new Exception(string.Format("Package setting {0} is not a valid type", entry.Key));

            if (options.DefaultTestNamePattern is not null)
                package.AddSetting(SettingDefinitions.DefaultTestNamePattern.WithValue(options.DefaultTestNamePattern), true);

            if (options.TestParameters.Count != 0)
                AddTestParametersSetting(package, options.TestParameters);

            if (options.ConfigurationFile is not null)
                package.AddSetting(SettingDefinitions.ConfigurationFile.WithValue(options.ConfigurationFile), true);

            if (options.ListResolutionStats)
                package.AddSetting(SettingDefinitions.ListResolutionStats.WithValue(true), true);

            return package;
        }

        private static string MakeFrameworkName(string runtimeFramework)
        {
            var parts = runtimeFramework.Split('-');

            if (parts.Length == 2)
            {
                string runtime = parts[0];
                Version version = new Version(parts[1]);
                string? identifier = null;

                switch (runtime)
                {
                    case "netcore":
                        identifier = FrameworkIdentifiers.NetCoreApp;
                        break;
                    case "net":
                        identifier = version.Major > 4 ? FrameworkIdentifiers.NetCoreApp : FrameworkIdentifiers.NetFramework;
                        break;
                }

                if (identifier is not null)
                    return $"{identifier},Version=v{version}";
            }

            throw new ArgumentException($"Invalid RuntimeFramework: {runtimeFramework}", nameof(runtimeFramework));
        }

        /// <summary>
        /// Sets test parameters, handling backwards compatibility.
        /// </summary>
        private static void AddTestParametersSetting(TestPackage testPackage, IDictionary<string, string> testParameters)
        {
            testPackage.AddSetting(SettingDefinitions.TestParametersDictionary.WithValue(testParameters), true);

            if (testParameters.Count != 0)
            {
                // This cannot be changed without breaking backwards compatibility with old frameworks.
                // Reserializes the way old frameworks understand, even if this runner's parsing is changed.

                var oldFrameworkSerializedParameters = new StringBuilder();
                foreach (var parameter in testParameters)
                    oldFrameworkSerializedParameters.Append(parameter.Key).Append('=').Append(parameter.Value).Append(';');

                testPackage.AddSetting(SettingDefinitions.TestParameters.WithValue(oldFrameworkSerializedParameters.ToString(0, oldFrameworkSerializedParameters.Length - 1)), true);
            }
        }

        private TestFilter CreateTestFilter(ConsoleOptions options)
        {
            ITestFilterBuilder builder = _filterService.GetTestFilterBuilder();

            foreach (string testName in options.TestList)
                builder.AddTest(testName);

            if (options.WhereClauseSpecified)
                builder.SelectWhere(options.WhereClause);

            return builder.GetFilter();
        }

        private bool VerifyEngineSupport(ConsoleOptions options)
        {
            if (!ResultFormatsValid(options))
                return false;

            if (options.RuntimeFrameworkSpecified && !RuntimeFrameworkAvailable(options.RuntimeFramework))
                return false;

            return true;
        }

        private bool ResultFormatsValid(ConsoleOptions options)
        {
            bool allOK = true;
            foreach (var spec in options.ResultOutputSpecifications)
            {
                bool specOK = false;
                foreach (var format in _resultService.Formats)
                    if (spec.Format == format)
                    {
                        specOK = true;
                        break;
                    }

                if (!specOK)
                    Console.WriteLine("Unknown result format: {0}", spec.Format);

                allOK &= specOK;
            }

            return allOK;
        }

        private bool RuntimeFrameworkAvailable(string tfm)
        {
            //RuntimeFramework requestedRuntime;
            //try
            //{
            //    requestedRuntime = RuntimeFramework.FromTFM(tfm);
            //}
            //catch (ArgumentException ex)
            //{
            //    _outWriter.WriteLine(ColorStyle.Error, ex.Message);
            //    return false;
            //}

            foreach (RuntimeFramework availableRuntime in _availableRuntimes.AvailableRuntimes)
            {
                if (availableRuntime.TFM == tfm)
                    return true;
            }

            _outWriter.WriteLine(ColorStyle.Error, $"The {tfm} runtime is not available on this machine");
            return false;
        }
    }
}
