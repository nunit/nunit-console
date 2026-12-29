// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System;
using System.Linq;
using System.Threading;
using NSubstitute;
using NSubstitute.ClearExtensions;
using NUnit.Common;
using NUnit.Engine.Services;
using NUnit.Framework;

namespace NUnit.Engine.Runners
{
    /// <summary>
    /// MasterTestRunner creates an engine runner for each operation and
    /// disposes it when the operation ends, so that test assemblies are
    /// not held between operations. See nunit/nunit-console#1425.
    /// </summary>
    [TestFixtureSource(nameof(TestData))]
    public class MasterTestRunnerLifetimeTests
    {
        private const int WAIT_TIMEOUT = 10000;

        private static readonly TestFixtureData[] TestData =
        {
            new TestFixtureData(new[] { "test.dll" }),
            new TestFixtureData(new[] { "test1.dll", "test2.dll" })
        };

        private readonly string[] _testFiles;

        private FakeServiceContext _services = null!;
        private TestPackage _package = null!;
        private ITestEngineRunner _engineRunner = null!;
        private MasterTestRunner _masterTestRunner = null!;

        public MasterTestRunnerLifetimeTests(params string[] testFiles)
        {
            _testFiles = testFiles;
        }

        [SetUp]
        public void Initialize()
        {
            _services = new FakeServiceContext();
            _services.Initialize();

            _engineRunner = Substitute.For<ITestEngineRunner>();
            _engineRunner.Load().Returns(_ => new TestEngineResult());
            _engineRunner.Reload().Returns(_ => new TestEngineResult());
            _engineRunner.Explore(Arg.Any<TestFilter>()).Returns(_ => new TestEngineResult());
            _engineRunner.Run(Arg.Any<ITestEventListener>(), Arg.Any<TestFilter>()).Returns(_ => new TestEngineResult());
            _services.TestRunnerFactory.MakeTestRunner(Arg.Any<TestPackage>()).ReturnsForAnyArgs(_engineRunner);

            _package = new TestPackage(_testFiles);
            _masterTestRunner = new MasterTestRunner(_services, _package);
        }

        [TearDown]
        public void Cleanup()
        {
            // Drop actions such as a throwing Dispose, so cleanup itself can't fail.
            _engineRunner.ClearSubstitute(ClearOptions.CallActions);

            _masterTestRunner.Dispose();
            _engineRunner.Dispose();
        }

        private static readonly TestCaseData[] Operations =
        {
            new TestCaseData(new Action<ITestRunner>(r => r.Load())).SetArgDisplayNames("Load"),
            new TestCaseData(new Action<ITestRunner>(r => r.Reload())).SetArgDisplayNames("Reload"),
            new TestCaseData(new Action<ITestRunner>(r => r.Explore(TestFilter.Empty))).SetArgDisplayNames("Explore"),
            new TestCaseData(new Action<ITestRunner>(r => r.CountTestCases(TestFilter.Empty))).SetArgDisplayNames("CountTestCases"),
            new TestCaseData(new Action<ITestRunner>(r => r.Run(null, TestFilter.Empty))).SetArgDisplayNames("Run"),
            new TestCaseData(new Action<ITestRunner>(r =>
                Assert.That(r.RunAsync(null, TestFilter.Empty).Wait(WAIT_TIMEOUT), "Run did not complete")))
                .SetArgDisplayNames("RunAsync"),
        };

        [TestCaseSource(nameof(Operations))]
        public void OperationDisposesItsEngineRunner(Action<ITestRunner> operation)
        {
            operation(_masterTestRunner);

            _engineRunner.Received(1).Dispose();
        }

        [TestCaseSource(nameof(Operations))]
        public void NextOperationGetsANewEngineRunner(Action<ITestRunner> operation)
        {
            operation(_masterTestRunner);
            _services.TestRunnerFactory.ClearReceivedCalls();

            // Unlike Explore, which may return a cached result, this always needs a runner.
            _masterTestRunner.CountTestCases(TestFilter.Empty);

            _services.TestRunnerFactory.ReceivedWithAnyArgs(1).MakeTestRunner(default!);
        }

        [Test]
        public void StopBeforeEngineRunnerCreationIsRetained([Values] bool force)
        {
            using var entered = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            int stopCalls = 0;
            int uncontrolledRuns = 0;
            _engineRunner.When(r => r.RequestStop()).Do(_ => Interlocked.Increment(ref stopCalls));
            _engineRunner.When(r => r.ForcedStop()).Do(_ => Interlocked.Increment(ref stopCalls));
            _engineRunner.Run(Arg.Any<ITestEventListener>(), Arg.Any<TestFilter>()).Returns(_ =>
            {
                if (Volatile.Read(ref stopCalls) == 0)
                    Interlocked.Increment(ref uncontrolledRuns);
                return new TestEngineResult();
            });
            _services.TestRunnerFactory.MakeTestRunner(Arg.Any<TestPackage>()).Returns(_ =>
            {
                entered.Set();
                if (!release.Wait(WAIT_TIMEOUT))
                    throw new TimeoutException("Runner construction was not released");
                return _engineRunner;
            });

            var run = _masterTestRunner.RunAsync(null, TestFilter.Empty);
            try
            {
                Assert.That(entered.Wait(WAIT_TIMEOUT), Is.True, "The factory was not entered");
                Assert.That(_masterTestRunner.IsTestRunning, Is.True);
                if (force)
                    _masterTestRunner.ForcedStop();
                else
                    _masterTestRunner.RequestStop();
            }
            finally
            {
                release.Set();
                Assert.That(run.Wait(WAIT_TIMEOUT), Is.True, "The released run did not finish");
            }

            Assert.Multiple(() =>
            {
                Assert.That(uncontrolledRuns, Is.Zero, "The early stop was lost and execution proceeded");
                Assert.That(run.Result.SelectNodes("test-suite[@label='Cancelled']")!.Count, Is.EqualTo(_testFiles.Length));
                Assert.That(_masterTestRunner.IsTestRunning, Is.False);
            });

            _masterTestRunner.Run(null, TestFilter.Empty);
            Assert.That(uncontrolledRuns, Is.EqualTo(1), "A later independent run inherited the stop");
        }

        [Test]
        public void EngineRunnerIsDisposedWhenRunThrows()
        {
            _engineRunner.Run(Arg.Any<ITestEventListener>(), Arg.Any<TestFilter>())
                .Returns(_ => throw new NUnitEngineException("Run failed"));

            Assert.That(() => _masterTestRunner.Run(null, TestFilter.Empty), Throws.TypeOf<NUnitEngineException>());

            _engineRunner.Received(1).Dispose();
        }

        [Test]
        public void UnloadErrorDoesNotLoseRunResult()
        {
            _engineRunner.When(r => r.Dispose()).Do(_ => throw new NUnitEngineUnloadException("Unload failed"));

            Assert.That(_masterTestRunner.Run(null, TestFilter.Empty).Name, Is.EqualTo("test-run"));
        }

        [Test]
        public void ExploreResultIsKeptAfterEngineRunnerIsDisposed()
        {
            _masterTestRunner.Explore(TestFilter.Empty);
            _engineRunner.ClearReceivedCalls();

            _masterTestRunner.Explore(TestFilter.Empty);

            _engineRunner.DidNotReceive().Explore(Arg.Any<TestFilter>());
        }

        [Test]
        public void ExploreWithDifferentFilterIsNotServedFromCache()
        {
            var first = new TestFilter("<filter><test>First</test></filter>");
            var second = new TestFilter("<filter><test>Second</test></filter>");

            _masterTestRunner.Explore(first);
            _masterTestRunner.Explore(second);
            _masterTestRunner.Explore(new TestFilter(second.Text));

            _engineRunner.Received(1).Explore(first);
            _engineRunner.Received(1).Explore(second);
        }

        [TestCaseSource(nameof(OperationsThatInvalidateExplore))]
        public void ExploreCacheIsInvalidatedWhenLoadingOrUnloading(Action<ITestRunner> operation)
        {
            _masterTestRunner.Explore(TestFilter.Empty);
            operation(_masterTestRunner);
            _engineRunner.ClearReceivedCalls();

            _masterTestRunner.Explore(TestFilter.Empty);

            _engineRunner.Received(1).Explore(TestFilter.Empty);
        }

        private static readonly TestCaseData[] OperationsThatInvalidateExplore =
        {
            new TestCaseData(new Action<ITestRunner>(r => r.Load())).SetArgDisplayNames("Load"),
            new TestCaseData(new Action<ITestRunner>(r => r.Reload())).SetArgDisplayNames("Reload"),
            new TestCaseData(new Action<ITestRunner>(r => r.Unload())).SetArgDisplayNames("Unload")
        };

        [Test]
        public void RandomSeedIsAddedWhenNotSpecified()
        {
            var seeds = LeafPackages().Select(p => p.Settings.HasSetting(SettingDefinitions.RandomSeed)
                ? (int?)p.Settings.GetValueOrDefault(SettingDefinitions.RandomSeed)
                : null).ToList();

            Assert.That(seeds, Has.None.Null, "Every assembly package needs a seed");
            Assert.That(seeds.Distinct().Count(), Is.EqualTo(1), "All assemblies use the same seed");
        }

        [Test]
        public void SpecifiedRandomSeedIsKept()
        {
            var package = new TestPackage(_testFiles);
            package.AddSetting(SettingDefinitions.RandomSeed.WithValue(1234), true);

            using (new MasterTestRunner(_services, package))
            {
                foreach (var leaf in package.Select(p => !p.HasSubPackages))
                    Assert.That(leaf.Settings.GetValueOrDefault(SettingDefinitions.RandomSeed), Is.EqualTo(1234));
            }
        }

        // Reported by oznetmaster on nunit/nunit-console#1998.
        [Test]
        public void AssemblySeedIsKeptWhenOthersHaveNone()
        {
            var package = new TestPackage("test1.dll", "test2.dll");
            package.SubPackages[0].AddSetting(SettingDefinitions.RandomSeed.WithValue(1234), true);

            using (new MasterTestRunner(_services, package))
            {
                Assert.That(package.SubPackages[0].Settings.GetValueOrDefault(SettingDefinitions.RandomSeed), Is.EqualTo(1234));
                Assert.That(package.SubPackages[1].Settings.HasSetting(SettingDefinitions.RandomSeed), Is.True, "The assembly without a seed gets one");
            }
        }

        [Test]
        public void TopLevelSeedIsUsedWhenNotCopiedToAssemblies()
        {
            var package = new TestPackage(_testFiles);
            package.AddSetting(SettingDefinitions.RandomSeed.WithValue(1234), false);

            using (new MasterTestRunner(_services, package))
            {
                foreach (var leaf in package.Select(p => !p.HasSubPackages))
                    Assert.That(leaf.Settings.GetValueOrDefault(SettingDefinitions.RandomSeed), Is.EqualTo(1234));
            }
        }

        private System.Collections.Generic.IList<TestPackage> LeafPackages() => _package.Select(p => !p.HasSubPackages);
    }
}
