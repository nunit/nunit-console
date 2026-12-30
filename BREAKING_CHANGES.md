# Breaking Changes in Version 4.0

This document lists the breaking changes between version 3 and version 4.0 of the NUnit console and engine. It is cumulative: it describes the current state of version 4 compared to version 3.23, not the changes from one beta to the next.

## General

### Versioning
We are now using semver 2.0 for all our versions. Pre-release versions are in the format `4.0.0-beta.1` rather than `4.0.0-beta1`.

The chocolatey.org community site doesn't support semver 2.0, so all our Chocolatey packages use the semver 1.0 format for the same version, wherever they are published. For example, version `4.0.0-beta.6` of a NuGet package is `4.0.0-beta006` for the Chocolatey package.

### Packaging
The zip package has been eliminated. Only nuget and chocolatey packages are provided.

### Platform Support
There are two builds of the console runner. `nunit-console` runs under .NET Framework 4.6.2 or later and `nunit-netcore-console` runs under .NET 10.0. This may be a breaking change for some users migrating from V3, where the .NET runner could also run under .NET 6.0 or .NET 8.0.

This is the platform the runner itself uses. Your tests may target other platforms, depending on the agents you have installed.

### Pluggable Agents
There are no longer built-in agents. All agents are now pluggable extensions and may be installed and uninstalled separately. In order to simplify things for the general user, the console runner comes with several bundled agents. The following agents are included:

* .NET Framework 4.6.2 Pluggable Agent
* .NET 8.0 Pluggable Agent
* .NET 9.0 Pluggable Agent
* .NET 10.0 Pluggable Agent
* .NET 11.0 Pluggable Agent

Changing the set of agents bundled will not be considered a breaking change in the future but may be done on any minor version change. This is because users are free to install and uninstall agents at any time.

### Version 3 Extensions
Most extensions built for version 3 can no longer be used and must be converted to the version 4 interfaces. If one is installed, it isn't run, and `--list-extensions` shows it with an error explaining why.

There are two exceptions: test event listeners and result writers built for version 3 are run through wrappers. The wrappers may not work for every extension and may not be supported in future versions, so we recommend converting these extensions as well.

All of our own extensions have been converted to the version 4 interfaces.

## Console Runner
These changes affect anyone who runs tests using the console runner.

### Renamed Runner
The console executable is now `nunit-console.exe` rather than `nunit3-console.exe`.

The .NET runner, installed as a dotnet tool from `NUnit.ConsoleRunner.NetCore`, is now run as `nunit-netcore-console` rather than `NUnit`. If you installed the tool locally, use `dotnet nunit-netcore-console` instead of `dotnet NUnit`. If you installed it globally, use `nunit-netcore-console` instead of `NUnit`.

### Command-Line Options
Various options have been removed or changed in some way. 

* The `--domain` option is no longer available.
* The `--process` option has been removed. Use `--inprocess` in place of `--process=InProcess`. `--process=Multiple` is now always the default, and there is no replacement for `--process=Separate`, which could run several assemblies in one process. See [Running Tests in Process](#running-tests-in-process) below.
* The `--framework` option now takes a target framework moniker (TFM), such as `net462` or `net8.0`. The older forms, such as `net-4.5`, `v4.0` or `mono-4.0`, are no longer accepted. There is currently no option to run tests under Mono.
* The `--testparam` option (short form `-tp`) and the deprecated `--params` option have been replaced by `--param` (short form `-p`).
* The `--timeout` option has been changed to `--testCaseTimeout`.
* Deprecated value `All` for the `--labels` option has been removed.
* The `--dispose-runners` option is still accepted but has no effect, because test runners are now always disposed after use.
* The default for the `--trace` option is now `Warning` rather than `Off`. Use `--trace=Off` to turn off internal trace logging.
* The `--teamcity` option has been removed. The console still enables the TeamCity extension automatically when it runs under TeamCity. To enable it elsewhere, use `--enable NUnit.Engine.Listeners.TeamCityEventListener`.

### Running Tests in Process
By default, each test assembly runs in a separate agent process. Use `--inprocess` to run tests in the console's own process.

In-process execution now uses an agent, just as separate processes do. The bundled .NET Framework 4.6.2 and .NET 10.0 agents support it. Tests can only run in process if the runner itself can load them:
* `nunit-console` runs only .NET Framework tests in process.
* `nunit-netcore-console` runs only .NET Core and .NET tests in process, and is only guaranteed to run those targeting .NET 10.0 or lower.

### Explore Reports Tests That Are Not Runnable
`--explore` now lists on stderr the tests the framework marked as not runnable, such as test cases whose `TestCaseSource` threw, with the reason and any stack trace. It also returns the code a run of the same tests would return: the number of such tests, or `-4` (`INVALID_TEST_FIXTURE`) if a fixture is not runnable, or `-2` (`INVALID_ASSEMBLY`) if an assembly is not. Previously it always returned `0`. Stdout and any requested explore output files are unchanged.

### Test Run Timeout Exit Code
When `--testRunTimeout` expires, the console returns `-6` (`TEST_RUN_TIMEOUT`) even if some tests have already failed. On systems that truncate process exit codes to eight bits, this is reported as `250`. The engine adds `timed-out="true"` to the final `test-run` XML element when the run's own timer fires. The existing `--stoponerror` exit codes are unchanged.

### Filters That Select No Tests
The console now gives a warning when `--test`, `--testlist` or `--where` selects no tests, and for each name in `--test` or `--testlist` that isn't found. The exit code is still `0`, unless you use the new `--fail-on-no-tests` option, which returns `-7` (`NO_TESTS_SELECTED`). On systems that truncate process exit codes to eight bits, this is reported as `249`. If any tests fail, the exit code is the number of failures, as usual. With `--explore`, the warnings go to stderr and the exit code doesn't change.

### Bundled Extensions
The `NUnit.Console` package, which combined the console runner with a set of extensions, is no longer published. Install `NUnit.ConsoleRunner`, and then any of these extensions you need:
* NUnit Project Loader
* VS Project Loader
* V2 Framework Driver
* V2 Result Writer

### TeamCity Extension
We no longer maintain or distribute the TeamCity event listener extension. It's now maintained by JetBrains as `NUnit.Extension.TeamCityEventListener` and must be installed separately.

## Engine
These changes affect people who call the engine directly, such as authors of alternative runners.

### TestEngineActivator
The `TestEngineActivator` class has been removed. Authors of runners should reference the NUnit.Engine package and use `new` to create an instance of `TestEngine`.

### TestPackages
The constructor for `TestPackage(string fileName)` no longer exists. Instead, `new TestPackage("test.dll")` now calls `TestPackage(params string[] testFile)`. This means that users are generally only able to create top-level anonymous TestPackages. Named sub-packages can be created using the `AddSubPackage` method. Older code using the string constructor will need to be rewritten.

`TestPackage` no longer implements `IXmlSerializable`.

### Package Settings
`TestPackage.Settings` is now a `PackageSettings` object rather than a dictionary. The settings the engine recognizes are defined in the `SettingDefinitions` class. `AddSetting` now takes an argument saying whether to apply the setting to subpackages, and throws an exception if the setting already exists. Use `ApplySetting` to replace an existing value. `TestPackage.GetSetting` has been removed. Use the methods of `TestPackage.Settings` instead, such as `GetValueOrDefault`.

### Agents
The engine package no longer comes with any agents. Authors of runners should reference packages for any agents they wish to use along with the engine itself.

### Process Model
The `ProcessModel` setting has been removed. To run tests in process, set `RequestedAgentType` to `InProcess` and reference the package for an agent that supports it.

### Engine Services
The `UserSettings` and `RecentFiles` services have been removed from the engine. This is only a breaking change for authors of 3rd party runners using those engine services. Runners should manage their own settings, which is what the console runner now does, making the change transparent to users of the runner.

`IServiceLocator.GetService<T>()` now throws an `NUnitEngineException` if the service isn't available, rather than returning null. Use `TryGetService<T>()` if the service may not be available. The overload taking a `Type` has been removed.

### Runtime Frameworks
`IRuntimeFramework` now identifies a framework by its `TFM` and `FrameworkName` properties. The `Id`, `FrameworkVersion`, `ClrVersion` and `Profile` properties have been removed.

### Logging
The `ILogger` and `ILogging` interfaces are no longer part of the engine API.

### Platform Support
The engine now targets .NET Framework 4.6.2 and .NET 10.0. Version 3 targeted .NET Framework 4.6.2 and .NET 8.0.

### Non-API Classes
The `nunit.engine.core` assembly no longer exists. The code it contained is now in `nunit.engine` or in separate packages: `NUnit.Common`, `NUnit.Extensibility` and `NUnit.Agent.Core`.

Many classes that were public in version 3 are now internal. Apart from creating a `TestEngine`, runners should use only the types in `nunit.engine.api`.

### Stopping a Run
`ITestRunner.StopRun(bool force)` has been replaced by two methods:
* `RequestStop()` replaces `StopRun(false)`. It asks the tests to stop and depends on their cooperation.
* `ForcedStop()` replaces `StopRun(true)`. It ends the run, killing agent processes if necessary.

### Test Assemblies Are No Longer Kept Loaded
Test assemblies are now loaded for each operation that needs them and released when it is complete, so that the files aren't locked between operations. The engine still keeps its description of the tests in memory until `Unload` is called. As a result:
* Calling `Explore` after `Load` returns the tests already in memory, without loading the assemblies again. Use `Reload` to pick up any changes.
* Calling `Run` loads the assemblies again, even after `Load` or `Explore`.
* Static initializers in the test assemblies are normally executed again each time the assemblies are loaded.
* The `DisposeRunners` setting is obsolete and has no effect.

There is one exception. When .NET tests are run in process, the assemblies stay loaded and the files stay locked until the program ends. Changes to the assemblies aren't picked up, and static initializers aren't executed again. See [nunit/NUnit.Agent.Core#25](https://github.com/nunit/NUnit.Agent.Core/issues/25). This doesn't apply to .NET Framework tests run in process, which are loaded in a separate `AppDomain`.

### Extension Service
In order to better isolate `NUnit.Extensibility`, `IExtensionService` no longer uses types from the extensibility API:
* `ExtensionPoints` and `Extensions` now return `ExtensionPointInfo` and `ExtensionInfo` objects, which are part of the engine API.
* `GetExtensionPoint` and `GetExtensionNodes` have been removed.

Extensions are now installed when the engine is initialized. To use extensions from another directory, add it to `ITestEngine.ExtensionDirectories` before calling `Initialize`. Calling `FindExtensionAssemblies` after that throws an `InvalidOperationException`.

## Extensions
These changes affect the authors of extensions.

### Extension Attributes
The attributes used to define extensions, such as `ExtensionAttribute`, are no longer part of the engine API. They are now in the `NUnit.Extensibility` namespace and the `NUnit.Extensibility.Api` package.

The `EngineVersion` property of `ExtensionAttribute` has been replaced by two optional properties:
* `HostVersion` is the minimum version of the program hosting the extension. We recommend leaving it out if the extension is intended for more than one host, as most engine extensions are. It's compared with the version of the runner rather than that of the engine, and each runner has its own version numbers. A runner that doesn't meet the requirement ignores the extension, with only a warning in the log.
* `ExtensibilityVersion` is the minimum version of `NUnit.Extensibility`. The default is 4.0, which is also the lowest value allowed.

### Extension Points
The paths of the engine's extension points have changed. This affects extensions that specify a `Path` as well as runners that look for an extension point by its path.

| Interface | Version 3 path | Version 4 path |
|---|---|---|
| `IProjectLoader` | `/NUnit/Engine/TypeExtensions/IProjectLoader` | `/NUnit/Engine/ProjectLoaders` |
| `IResultWriter` | `/NUnit/Engine/TypeExtensions/IResultWriter` | `/NUnit/Engine/ResultWriters` |
| `ITestEventListener` | `/NUnit/Engine/TypeExtensions/ITestEventListener` | `/NUnit/Engine/TestEventListeners` |
| `IService` | `/NUnit/Engine/TypeExtensions/IService` | `/NUnit/Engine/Services` |
| `IDriverFactory` | `/NUnit/Engine/TypeExtensions/IDriverFactory` | `/NUnit/Agent/FrameworkDrivers` |

### Framework Drivers
Framework drivers are now loaded by the agents rather than by the engine. The interfaces have changed as follows:
* `IDriverFactory.GetDriver` has a new `id` argument, giving the ID the driver should use.
* `IFrameworkDriver.ID` is now read-only.
* `IFrameworkDriver.RunAsync` has been added.
* `IFrameworkDriver.StopRun(bool force)` has been replaced by `RequestStop` and `ForcedStop`.
