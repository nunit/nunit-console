# NUnit Console and Engine 4.0.0

> DRAFT for review. This file is temporary. It will be removed once the text is published on the documentation site. See nunit/nunit-console#2026.

These notes cover everything that's new in version 4.0 compared with version 3.23. The notes for each beta are on the [GitHub releases page](https://github.com/nunit/nunit-console/releases).

Version 4.0 is a major release, and some changes may require you to update your scripts, extensions or custom runners. Please read [Breaking Changes in Version 4.0](https://github.com/nunit/nunit-console/blob/main/BREAKING_CHANGES.md) before upgrading.

## Highlights

* **The .NET runner is now a full console runner.** It runs each test assembly in a separate process, using the same agents as the .NET Framework runner, and can run .NET Framework tests on Windows. It now needs the .NET 10 runtime.
* **Agents are now extensions.** You can add or remove support for a target framework without waiting for a new release of the console.
* **More control from the command line.** New options limit the time taken by a run, shorten the report of tests not run, and run tests on the main thread.
* **The engine is easier to build on.** The API is smaller and better defined, and is separate from the code we use to implement it.

## Features

### Running Tests

* **The .NET runner runs tests in separate processes.** Version 3 ran them all in the runner's own process. Options that need a separate process, such as `--agents`, are now available in both runners. ([#477](https://github.com/nunit/nunit-console/issues/477), [#1101](https://github.com/nunit/nunit-console/issues/1101))
* **The .NET runner can run .NET Framework tests** on Windows. ([#465](https://github.com/nunit/nunit-console/issues/465))
* **The .NET runner is available from Chocolatey** as `nunit-console-runner-netcore`, as well as being a dotnet tool. Both need the .NET 10 runtime. ([#2005](https://github.com/nunit/nunit-console/issues/2005))

### Command-Line Options

* **`--testRunTimeout`** sets a time limit for the entire test run. ([#437](https://github.com/nunit/nunit-console/issues/437))
* **`--omitignored`, `--omitexplicit` and `--omitnotrunreport`** leave out some or all of the report of tests not run. ([#431](https://github.com/nunit/nunit-console/issues/431))
* **`--mainthread`** runs tests on the main thread. ([#1881](https://github.com/nunit/nunit-console/pull/1881))
* **`--framework`** takes a target framework moniker, such as `net8.0`. ([#1890](https://github.com/nunit/nunit-console/issues/1890))
* **`--list-resolution-stats`** shows how the assemblies your .NET tests depend on were found.

### Agents

* **All agents are now pluggable extensions.** Agents for .NET Framework 4.6.2 and .NET 8.0, 9.0, 10.0 and 11.0 come with the console, and you can add others. ([#909](https://github.com/nunit/nunit-console/issues/909), [#1673](https://github.com/nunit/nunit-console/issues/1673))
* **Running tests in process now depends on the agents you have installed.** `--inprocess` needs an agent that supports it: the .NET Framework 4.6.2 agent for `nunit-console`, or the .NET 10.0 agent for `nunit-netcore-console`. The bundled agents work without any extra steps. If you install agents yourself, use at least version 4.1.4 of the .NET Framework agent or 4.0.1 of the .NET 10.0 agent. ([#1726](https://github.com/nunit/nunit-console/issues/1726))
* **Our agents can be run directly** from the command line with a single test assembly, which is useful when tracking down a problem. Authors of third-party agents can choose whether to support this. ([#1623](https://github.com/nunit/nunit-console/issues/1623))

### Extensions

* **Extensions have their own API,** in the `NUnit.Extensibility.Api` package. ([#1049](https://github.com/nunit/nunit-console/issues/1049), [#1980](https://github.com/nunit/nunit-console/issues/1980))
* **Test event listeners and result writers built for version 3 can still be used,** through wrappers. ([#1649](https://github.com/nunit/nunit-console/issues/1649), [#1940](https://github.com/nunit/nunit-console/issues/1940))
* **Framework drivers are loaded by the agents,** so they no longer have to run under the same framework as the console. The options for finding, enabling and disabling extensions apply to them too. ([#1978](https://github.com/nunit/nunit-console/issues/1978), [#2018](https://github.com/nunit/nunit-console/issues/2018))

### Engine API

* **Runners can choose the type of agent to use,** including one that runs tests in process. ([#1983](https://github.com/nunit/nunit-console/issues/1983))
* **Package settings are now type-safe** and defined in one place, the `SettingDefinitions` class. ([#1686](https://github.com/nunit/nunit-console/issues/1686), [#1774](https://github.com/nunit/nunit-console/issues/1774))

## Enhancements

* **Test assemblies aren't locked between operations,** so a custom runner no longer prevents you from rebuilding them. The exception is .NET tests run in process, which stay loaded until the program ends. ([#1425](https://github.com/nunit/nunit-console/issues/1425))
* **Internal trace logs warnings and errors by default,** and log files are created only when there is something to write. ([#1792](https://github.com/nunit/nunit-console/issues/1792), [#1815](https://github.com/nunit/nunit-console/issues/1815))
* **`--explore` reports tests that aren't runnable,** with the reason. ([#658](https://github.com/nunit/nunit-console/issues/658))
* **`--list-extensions` gives more information.** It shows the exact framework each extension targets, and the reason if one can't be used. ([#1866](https://github.com/nunit/nunit-console/issues/1866), [NUnit.Extensibility #23](https://github.com/nunit/NUnit.Extensibility/issues/23))
* **`--debug-agent` is available in release builds,** along with a new `--debug-console` option. They aren't shown by `--help`. ([#1913](https://github.com/nunit/nunit-console/issues/1913))
* **Each agent has its own name,** so you can tell which one is running your tests. ([#877](https://github.com/nunit/nunit-console/issues/877))
* **The indentation of console output is consistent.** ([#772](https://github.com/nunit/nunit-console/issues/772))
* **.NET Remoting is no longer used** for communication with agents. ([#1660](https://github.com/nunit/nunit-console/issues/1660))
* **`RunAsync` runs tests asynchronously** in the agent and the framework, not only in the engine. ([#1688](https://github.com/nunit/nunit-console/issues/1688))

## Bugs

* **Stopping a run now works for .NET tests.** Agents didn't receive the request while tests were running. ([#1187](https://github.com/nunit/nunit-console/issues/1187))
* **Different versions of the engine API no longer conflict.** Its assembly version stays the same for all 4.x releases, and changes between stable 4.x releases only add to it. ([#826](https://github.com/nunit/nunit-console/issues/826))
* **Unloading and then loading tests in process** no longer causes a crash. ([#522](https://github.com/nunit/nunit-console/issues/522))
* **Test names containing characters that XML doesn't allow** now cause a clear error, rather than an invalid filter. ([#491](https://github.com/nunit/nunit-console/issues/491))
* **The number of tests is now reported at the start of a run,** except when `--agents` is used. The console always reported 0 before. ([#441](https://github.com/nunit/nunit-console/issues/441))
