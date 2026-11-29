// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System.Threading;
using NUnit.Framework;

namespace NUnit.TestData
{
    // These tests are targets for the engine's stop tests, which select
    // them by category. They are never meant to be run on their own.

    [TestFixture]
    public class HangingFixture
    {
        // Ignores a cooperative stop. Only a forced stop ends it.
        [Test, Category("Hangs")]
        public void Hangs()
        {
            Thread.Sleep(Timeout.Infinite);
        }
    }

    [TestFixture]
    public class SlowFixture
    {
        // Ten tests of half a second each. A cooperative stop ends the run
        // after the current test, well before all ten have run.
        [Test, Category("Slow")]
        public void Slow([Range(1, 10)] int n)
        {
            Thread.Sleep(500);
        }
    }
}
