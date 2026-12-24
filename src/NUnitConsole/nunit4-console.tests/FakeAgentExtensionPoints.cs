// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using NUnit.Extensibility;

// The extension point an agent built on NUnit.Agent.Core declares. ExtensionListingTests
// use this test assembly in place of an agent's nunit.agent.core.dll.
[assembly: ExtensionPoint("/NUnit/Agent/FrameworkDrivers", typeof(NUnit.Engine.Extensibility.IDriverFactory),
    Description = "Factories for drivers that run tests written with frameworks other than NUnit 3 and 4.")]
