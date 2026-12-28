// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

#if NETCOREAPP3_1_OR_GREATER

using Microsoft.Extensions.DependencyModel;
using Microsoft.Extensions.DependencyModel.Resolution;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Xml.Linq;
using TestCentric.Metadata;

namespace NUnit.Engine.Internal
{
    internal sealed class TestAssemblyResolver : IDisposable
    {
        private static readonly Logger log = InternalTrace.GetLogger(typeof(TestAssemblyResolver));

        private readonly AssemblyLoadContext _loadContext;
        private readonly string _basePath;
        private readonly AssemblyDependencyResolver _assemblyDependencyResolver;

        // Our Strategies for resolving references
        List<ResolutionStrategy> ResolutionStrategies;

        public TestAssemblyResolver(AssemblyLoadContext loadContext, string testAssemblyPath)
        {
            _loadContext = loadContext;
            _basePath = Path.GetDirectoryName(testAssemblyPath);
            // Mobile runtimes (Android, iOS) do not support AssemblyDependencyResolver. There is
            // no deps.json to read there, so the other resolution strategies are all we need.
            try
            {
                _assemblyDependencyResolver = new AssemblyDependencyResolver(testAssemblyPath);
            }
            catch (PlatformNotSupportedException)
            {
            }
#if NET8_0_OR_GREATER
            AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", _basePath);
#endif

            InitializeResolutionStrategies(loadContext, testAssemblyPath);

            _loadContext.Resolving += OnResolving;
        }

        private void InitializeResolutionStrategies(AssemblyLoadContext loadContext, string testAssemblyPath)
        {
            // Decide whether to try WindowsDeskTop and/or AspNetCore runtimes before any others.
            // We base this on direct references only, so we will eventually try each of them
            // later in case there are any indirect references.
            AssemblyDefinition assemblyDef = AssemblyDefinition.ReadAssembly(testAssemblyPath);
            bool tryWindowsDesktopFirst = false;
            bool tryAspNetCoreFirst = false;
            foreach (var reference in assemblyDef.MainModule.GetTypeReferences())
            {
                string fn = reference.FullName;
                if (fn.StartsWith("System.Windows.") || fn.StartsWith("PresentationFramework") || fn == "WindowsBase")
                    tryWindowsDesktopFirst = true;
                if (fn.StartsWith("Microsoft.AspNetCore."))
                    tryAspNetCoreFirst = true;
            }

            // Initialize the list of ResolutionStrategies in the best order depending on
            // what we learned.
            ResolutionStrategies = new List<ResolutionStrategy>();

            // Assemblies from the additional runtimes must match the bitness of this process
            bool x86 = !Environment.Is64BitProcess;

            if (tryWindowsDesktopFirst)
                ResolutionStrategies.Add(new WindowsDesktopStrategy(x86));
            if (tryAspNetCoreFirst)
                ResolutionStrategies.Add(new AspNetCoreStrategy(x86));

            ResolutionStrategies.Add(new TrustedPlatformAssembliesStrategy());
            ResolutionStrategies.Add(new RuntimeLibrariesStrategy(loadContext, testAssemblyPath));

            if (!tryWindowsDesktopFirst)
                ResolutionStrategies.Add(new WindowsDesktopStrategy(x86));
            if (!tryAspNetCoreFirst)
                ResolutionStrategies.Add(new AspNetCoreStrategy(x86));
        }

        public void Dispose()
        {
            _loadContext.Resolving -= OnResolving;
        }

        public Assembly Resolve(AssemblyLoadContext context, AssemblyName assemblyName)
        {
            return OnResolving(context, assemblyName);
        }

        public void DisplayResolutionStats()
        {
            log.Info("Assembly Resolution Stats:");
            foreach (var strategy in ResolutionStrategies)
                log.Info($"  {strategy.Name} - Calls: {strategy.Calls} Resolved: {strategy.Resolved}");
        }

        private Assembly OnResolving(AssemblyLoadContext loadContext, AssemblyName assemblyName)
        {
            var runtimeResolverPath = _assemblyDependencyResolver?.ResolveAssemblyToPath(assemblyName);
            if (!string.IsNullOrEmpty(runtimeResolverPath) && File.Exists(runtimeResolverPath))
            {
                var loadedAssembly = _loadContext.LoadFromAssemblyPath(runtimeResolverPath);
                if (loadedAssembly != null)
                {
                    log.Info($"Assembly {assemblyName} ({loadedAssembly}) is loaded using the deps.json info");
                    return loadedAssembly;
                }
            }

            foreach (var strategy in ResolutionStrategies)
            {
                strategy.Calls++;
                if (strategy.TryToResolve(loadContext, assemblyName, out Assembly loadedAssembly))
                {
                    strategy.Resolved++;
                    return loadedAssembly;
                }
            }

            // Load assemblies that are dependencies, and in the same folder as the test assembly,
            // but are not fully specified in test assembly deps.json file. This happens when the
            // dependencies reference in the csproj file has CopyLocal=false, and for example, the
            // reference is a projectReference and has the same output directory as the parent.
            foreach (var extension in new string[] { ".dll", ".exe" })
            {
                string assemblyPath = Path.Combine(_basePath, assemblyName.Name + extension);
                if (File.Exists(assemblyPath))
                {
                    var loadedAssembly = _loadContext.LoadFromAssemblyPath(assemblyPath);
                    if (loadedAssembly != null)
                    {
                        log.Info($"Assembly {assemblyName.Name} ({assemblyPath}) is loaded using base path");
                        return loadedAssembly;
                    }
                }
            }

            log.Info("Cannot resolve assembly '{0}'", assemblyName);
            return null;
        }
    }

    public abstract class ResolutionStrategy
    {
        public string Name => GetType().Name;
        public int Calls { get; set; }
        public int Resolved { get; set; }

        public abstract bool TryToResolve(
            AssemblyLoadContext loadContext, AssemblyName assemblyName, out Assembly loadedAssembly);
    }

    public class TrustedPlatformAssembliesStrategy : ResolutionStrategy
    {
        private static readonly Logger log = InternalTrace.GetLogger(typeof(TrustedPlatformAssembliesStrategy));

        public override bool TryToResolve(
            AssemblyLoadContext loadContext, AssemblyName assemblyName, out Assembly loadedAssembly)
        {
            return TryLoadFromTrustedPlatformAssemblies(loadContext, assemblyName, out loadedAssembly);
        }

        private static bool TryLoadFromTrustedPlatformAssemblies(
            AssemblyLoadContext loadContext, AssemblyName assemblyName, out Assembly loadedAssembly)
        {
            // https://learn.microsoft.com/en-us/dotnet/core/dependency-loading/default-probing
            loadedAssembly = null;
            var trustedAssemblies = AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string;
            if (string.IsNullOrEmpty(trustedAssemblies))
            {
                return false;
            }

            var separator = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? ";" : ":";
            foreach (var assemblyPath in trustedAssemblies.Split(separator))
            {
                var fileName = Path.GetFileNameWithoutExtension(assemblyPath);
                if (FileMatchesAssembly(fileName) && File.Exists(assemblyPath))
                {
                    loadedAssembly = loadContext.LoadFromAssemblyPath(assemblyPath);
                    log.Info("'{0}' assembly is loaded from trusted path '{1}'", assemblyPath, loadedAssembly.Location);

                    return true;
                }
            }

            return false;

            bool FileMatchesAssembly(string fileName) =>
                string.Equals(fileName, assemblyName.Name, StringComparison.InvariantCultureIgnoreCase);
        }
    }

    public class RuntimeLibrariesStrategy : ResolutionStrategy
    {
        private static readonly Logger log = InternalTrace.GetLogger(typeof(RuntimeLibrariesStrategy));

        private readonly DependencyContext _dependencyContext;
        private readonly CompositeCompilationAssemblyResolver _assemblyResolver;

        public RuntimeLibrariesStrategy(AssemblyLoadContext loadContext, string testAssemblyPath)
        {
            _dependencyContext = DependencyContext.Load(loadContext.LoadFromAssemblyPath(testAssemblyPath));

            _assemblyResolver = new CompositeCompilationAssemblyResolver(
            [
                new AppBaseCompilationAssemblyResolver(Path.GetDirectoryName(testAssemblyPath)),
                new ReferenceAssemblyPathResolver(),
                new PackageCompilationAssemblyResolver()
            ]);
        }

        public override bool TryToResolve(
            AssemblyLoadContext loadContext, AssemblyName assemblyName, out Assembly loadedAssembly)
        {
            foreach (var library in _dependencyContext.RuntimeLibraries)
            {
                var wrapper = new CompilationLibrary(
                    library.Type,
                    library.Name,
                    library.Version,
                    library.Hash,
                    library.RuntimeAssemblyGroups.SelectMany(g => g.AssetPaths),
                    library.Dependencies,
                    library.Serviceable);

                var assemblies = new List<string>();
                _assemblyResolver.TryResolveAssemblyPaths(wrapper, assemblies);

                foreach (var assemblyPath in assemblies)
                {
                    if (assemblyName.Name == Path.GetFileNameWithoutExtension(assemblyPath))
                    {
                        loadedAssembly = loadContext.LoadFromAssemblyPath(assemblyPath);
                        log.Info("'{0}' ({1}) assembly is loaded from runtime libraries {2} dependencies",
                            assemblyName,
                            loadedAssembly.Location,
                            library.Name);

                        return true;
                    }
                }
            }

            loadedAssembly = null;
            return false;
        }
    }

    public class AdditionalRuntimesStrategy : ResolutionStrategy
    {
        private string _runtimeName;
        private bool _x86;

        public AdditionalRuntimesStrategy(string runtimeName, bool x86)
        {
            _runtimeName = runtimeName;
            _x86 = x86;
        }

        public override bool TryToResolve(AssemblyLoadContext loadContext, AssemblyName assemblyName, out Assembly loadedAssembly)
        {
            loadedAssembly = null;

            if (!DotNet.FindBestRuntime(assemblyName.Version, _runtimeName, _x86, out DotNet.RuntimeInfo runtime))
                return false;

            string candidate = Path.Combine(runtime.Path, runtime.Version.ToString(), assemblyName.Name + ".dll");
            if (!File.Exists(candidate))
                return false;

            loadedAssembly = loadContext.LoadFromAssemblyPath(candidate);
            return true;
        }
    }

    public class WindowsDesktopStrategy : AdditionalRuntimesStrategy
    {
        public WindowsDesktopStrategy(bool x86) : base("Microsoft.WindowsDesktop.App", x86) { }
    }

    public class AspNetCoreStrategy : AdditionalRuntimesStrategy
    {
        public AspNetCoreStrategy(bool x86) : base("Microsoft.AspNetCore.App", x86) { }
    }
}
#endif
