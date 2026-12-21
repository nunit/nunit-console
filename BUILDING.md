# Building NUnit 3 Console and Engine

NUnit 3 consists of three separate layers: the Framework, the Engine and the Console Runner. This repository contains the Engine and Console Runner. The source code is kept in the GitHub repository at https://github.com/nunit/nunit-console. Source for the framework can be found at https://github.com/nunit/nunit

Note that assemblies in one layer must not reference those in any other layer, except as follows:
 * The console runner references the nunit.engine.api assembly, but not the nunit.engine assembly.
 * Tests in any layer reference nunit.framework.
Developers should make sure not to introduce any other references.

There are two ways to build NUnit: using the solution file in an IDE or through the build script.
See also [Building and testing for Linux on a Windows machine](#building-and-testing-for-linux-on-a-windows-machine).

## Prerequisites

- Visual Studio 2022 or newer to build on Windows
- .NET 10.0 or newer

## Solution Build

All projects are built together using a single Visual Studio solution NUnitConsole.sln, which may be
built with Visual Studio or on the command line using Cake. The projects all place their output in
a common bin directory.

The solution build is useful for verifying that everything builds correctly but doesn't create packages or run any tests. Developers working on this project are advised to run the build script periodically.

## Build Script

We use **Cake** (https://cakebuild.net) to build NUnit for distribution. Our standard script targets are all wrapped in what **Cake** calls a recipe. `NUnit.Cake.Recpe` is currently used for building the runner, engine and a number of our extensions. To see all the various targets and options our recipe supports, enter `build --usage` at the command-line. **Note:** We cannot use `--help` because **Cake** uses that option for it's own help.

The primary script that sets our options for building, running tests and packaging is `build.cake`. To reduce the size of `build.cake`, our package test definitions are included from a separate file, `package-tests.cake`. There are two places in the script where we specify options.

 1. In the call to `BuildSettings.Initialize`, general options for he entire build are given. Eventually, we hope to add a help screen that explains the available options. At this time, you will need to examine the [source code](https://github.com/nunit/NUnit.Cake.Recipe/blob/main/recipe/build-settings.cake). 
 2. Our packages are all defined in `build.cake` by instantiating objects of type `NuGetPackage` or `ChocolateyPackage`. Once again, for documentation of available constructor arguments, you should examine the code for [NuGetPackage](https://github.com/nunit/NUnit.Cake.Recipe/blob/main/recipe/nuget-package.cake) and [ChocolatePackage](https://github.com/nunit/NUnit.Cake.Recipe/blob/main/recipe/chocolatey-package.cake).

The build is normally started by running `build` or `build.ps1` on Windows or `build.sh` on Linux. The three comands are functionally identical. They check that the necessary software is installed and then run `dotnet cake`. When running on a local machine where you know that everything is properly installed, you may use `dotnet cake` directly but it should not be used on uninitialized build agents.
 
For development purposes, the usual commands to run are...
 * `build` alone, to simply compile everything.
 * `build -t Test` to compile and run unit tests.
 * `build -t Package` to compile, create packages and test them.
 * `build -t Test -t Package` to compile, unit test and create and test packages.

The modern console's dotnet tool package and framework-dependent ZIP share the
same published payload. `build -t BuildPackages` creates both in `packages/`,
and the normal package test exercises the extracted ZIP. The modern Chocolatey
package uses the matching console files and installs its agents as dependencies.

### Selecting development test suites

Tests remain in their existing assemblies. Use these script targets when working
on a particular layer (examples use the Windows command-line wrapper):

| Command | Selection | Failure policy |
| --- | --- | --- |
| `build -t TestUnit` | Tests without Integration, Acceptance or PendingAcceptance categories | Required |
| `build -t TestIntegration` | Integration tests, excluding pending work | Required |
| `build -t TestAcceptance` | Acceptance tests, excluding pending work | Required |
| `build -t TestPendingAcceptance` | Explicitly pending acceptance tests | Test failures are reported; execution/report errors fail |
| `build -t Test` | All tests except pending acceptance work | Required; used by CI |
| `build -t TestAll` | Required tests, followed by pending acceptance reporting | Required regressions still fail the build |

After compiling, append `--nobuild` to use the existing binaries. Multiple targets
may be combined, for example `build -t TestUnit -t TestIntegration --nobuild`.
Each selection is restored afterward, so a development target cannot narrow a
subsequent `Test` target in the same invocation. The existing `--notests` option
continues to suppress test execution.

NUnit XML reports are written separately for each configuration, selection,
runtime and assembly under `packages/results/tests/`. CI already uploads this
directory with its other test results. CI requests `TestAll` before its normal
build, package and publication target, so pending progress is reported before
publication. A failing required suite stops the build;
pending failures are reported as warnings and retained in their XML reports.

NUnit permits arbitrary category names. This repository uses the following
standard conventions to select test suites:

* Unit tests have none of the `Integration`, `Acceptance` or `PendingAcceptance`
  categories. Other category names do not remove a test from the unit selection.
* `Integration` identifies tests crossing component boundaries or launching
  processes.
* `Acceptance` identifies feature-level scenarios. `Integration` and `Acceptance`
  are mutually exclusive: choose the scope that describes the test.
* `PendingAcceptance` is an additional marker on an `Acceptance` test for an
  explicitly unfinished feature, not a separate test scope. Such tests carry
  both categories and run in the pending progress suite rather than the required
  acceptance suite. Do not combine this marker with `Integration`.

In mixed fixtures, apply categories to individual methods rather than moving
small unit tests into the broader suite. This initial classification
covers the agency exit, ownership and local-process release tests; it is not an
exhaustive reclassification of every existing fixture.

Test scope and feature maturity are separate. Completed behavior, including
implemented beta features, remains required regression coverage regardless of
its category. A pending acceptance test must have a `Description` linking its
tracking issue and explaining the missing behavior. Do not mark an existing
regression pending merely because it fails during a refactoring. Update
assertions which unnecessarily constrain the implementation while retaining
coverage of the supported behavior.

When a feature becomes supported, remove `PendingAcceptance` and keep its
acceptance scenarios as required regressions. Before a beta or final release,
review pending cases against the advertised feature set: no supported capability
may depend on pending tests being excluded. Unimplemented proposals may remain
pending only if they are explicitly outside that release's supported scope.

The existing acceptance-folder fixture which checks that an engine can be
instantiated inside a test remains a unit test. Existing ignored or explicit
tests retain their existing behavior; categories do not enable them.

### Package tests of the dotnet tool and path length

The dotnet tool carries the bundled agents inside its own install folder, about 190
characters below the folder it is installed into. Windows can't start the .NET Framework
agents from a path much over 250 characters. For that reason, the package tests install
the tool under the system temp folder (`TEMP` on Windows), in a folder named
`nunit-tool-` followed by a short hash of your checkout's path, not under `packages/tests`.

With the usual temp folder, `C:\Users\<name>\AppData\Local\Temp`, this leaves room for a
user name of about 15 characters. The build prints the length of the longest installed
exe path, and a warning if it is over 252 characters. If you see the warning, or the .NET 4.6.2 package
tests of the tool fail with "The filename or extension is too long", set `TEMP` to a
shorter folder, such as `C:\Temp`, before running the build.

### Building and testing for Linux on a Windows machine

> _**NOTE:** Instructions in this section have not yet been verified on the latest build of the console and engine.
If you find problems, please file an issue._

Most of the time, it's not necessary to build or run tests on platforms other than your primary
platform. The continuous integration which runs on every PR is enough to catch any problems.

Once in a while you may find it desirable to be primarily developing the repository on a Windows
machine but to run Linux tests on the same set of files while you edit them in Windows.
One convenient way to do this is to pass the same arguments to
[build-mono-docker.ps1](.\build-mono-docker.ps1) that you would pass to build.ps1. It requires
[Docker](https://docs.docker.com/docker-for-windows/install/) to be installed.

For example, to build and test everything: `.\build-mono-docker.ps1 -t test`

This will build a docker image and run a temporary container
based on the [Mono image](https://hub.docker.com/r/library/mono/) and adding in
.NET Core. The script mounts the repo inside the container and executes the
[build.sh](build.sh) Cake bootstrapper with the arguments you specify.

The first build will be slow as it builds the new image, but subsequent runs will
be much quicker.
