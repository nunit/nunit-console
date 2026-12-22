// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Extensibility;
using NUnit.FileSystemAccess;

namespace NUnit.Engine.Services
{
    /// <summary>
    /// The ExtensionService discovers ExtensionPoints and Extensions and
    /// maintains them in a database. It can return extension nodes or
    /// actual extension objects on request.
    /// </summary>
    internal class ExtensionService : Service, IExtensionService
    {
        private const string ENGINE_TYPE_EXTENSION_PATH = "/NUnit/Engine/TypeExtensions/";

        private static readonly Assembly THIS_ASSEMBLY = typeof(ExtensionService).Assembly;
        private static readonly bool RUNNING_UNDER_CHOCOLATEY =
            System.IO.File.Exists(Path.Combine(Path.GetDirectoryName(THIS_ASSEMBLY.Location)!, "VERIFICATION.txt"));
        private static readonly string PACKAGE_PREFIX = RUNNING_UNDER_CHOCOLATEY ? "nunit-extension-" : "NUnit.Extension.";

        // The Extension Manager is available internally to allow direct
        // access to ExtensionPoints and ExtensionNodes.
        internal readonly ExtensionManager _extensionManager;

        public ExtensionService()
        {
            _extensionManager = new ExtensionManager
            {
                TypeExtensionPath = ENGINE_TYPE_EXTENSION_PATH,
                PackagePrefixes = [PACKAGE_PREFIX]
            };
        }

        internal ExtensionService(IFileSystem fileSystem)
            : this(fileSystem, new DirectoryFinder(fileSystem))
        {
            _extensionManager = new ExtensionManager(fileSystem)
            {
                TypeExtensionPath = ENGINE_TYPE_EXTENSION_PATH,
                PackagePrefixes = [PACKAGE_PREFIX]
            };
        }

        internal ExtensionService(IFileSystem fileSystem, IDirectoryFinder directoryFinder)
        {
            _extensionManager = new ExtensionManager(fileSystem, directoryFinder)
            {
                TypeExtensionPath = ENGINE_TYPE_EXTENSION_PATH,
                PackagePrefixes = [PACKAGE_PREFIX]
            };
        }

        // Additional directories searched when the service starts, after the
        // automatic search from the host assembly.
        private readonly List<string> _extensionDirectories = new List<string>();

        internal IReadOnlyList<string> ExtensionDirectories => _extensionDirectories.AsReadOnly();

        // Package settings that pass the extension directories and the requests to
        // enable or disable extensions to agents, which find their own extensions.
        // NUnit.Agent.Core has its own copy of these names.
        internal const string EXTENSION_DIRECTORIES_SETTING = "ExtensionDirectories";
        internal const string ENABLED_EXTENSIONS_SETTING = "EnabledExtensions";
        internal const string DISABLED_EXTENSIONS_SETTING = "DisabledExtensions";

        // Every request to enable or disable an extension, including those for
        // extensions the engine doesn't host. Only the last request for each is kept.
        private readonly List<string> _enabledExtensions = new List<string>();
        private readonly List<string> _disabledExtensions = new List<string>();

        internal IReadOnlyList<string> EnabledExtensions => _enabledExtensions.AsReadOnly();

        internal IReadOnlyList<string> DisabledExtensions => _disabledExtensions.AsReadOnly();

        /// <summary>
        /// Sets the additional directories to search. TestEngine calls this before
        /// starting services. All extensions are found and installed at start, so
        /// directories can't be set afterwards. Relative directories are recorded
        /// as absolute, since agents don't share the engine's current directory.
        /// </summary>
        internal void SetExtensionDirectories(IEnumerable<string> directories)
        {
            CheckNotStarted();

            _extensionDirectories.Clear();
            _extensionDirectories.AddRange(directories.Select(Path.GetFullPath));
        }

        private void CheckNotStarted()
        {
            if (Status != ServiceStatus.Stopped)
                throw new InvalidOperationException(
                    "Extensions are installed when the engine is initialized. Add directories to ITestEngine.ExtensionDirectories before initializing it.");
        }

        #region IExtensionService Implementation

        /// <summary>
        /// Gets information about all extension points in the engine, each with
        /// its extensions, as a snapshot.
        /// </summary>
        IEnumerable<ExtensionPointInfo> IExtensionService.ExtensionPoints =>
            this.ExtensionPoints.Select(ExtensionInfoConverter.ToInfo).ToArray();

        /// <summary>
        /// Gets information about all installed extensions, as a snapshot.
        /// </summary>
        IEnumerable<ExtensionInfo> IExtensionService.Extensions =>
            this.Extensions.Select(ExtensionInfoConverter.ToInfo).ToArray();

        /// <summary>
        /// Find candidate extension assemblies starting from a given base directory,
        /// and using the contained '.addins' files to direct the search.
        /// </summary>
        /// <param name="initialDirectory">Path to the initial directory.</param>
        /// <summary>
        /// Obsolete: adds a directory to be searched when the service starts.
        /// Throws once the service has started.
        /// </summary>
        [Obsolete("Add the directory to ITestEngine.ExtensionDirectories before the engine is initialized. This method will be removed in 5.0.")]
        public void FindExtensionAssemblies(string initialDirectory)
        {
            CheckNotStarted();

            _extensionDirectories.Add(Path.GetFullPath(initialDirectory));
        }

        /// <summary>
        /// Enable or disable an extension. The request is also recorded for agents,
        /// which host extensions the engine doesn't, such as framework drivers.
        /// </summary>
        public void EnableExtension(string typeName, bool enabled)
        {
            _extensionManager.EnableExtension(typeName, enabled);

            _enabledExtensions.Remove(typeName);
            _disabledExtensions.Remove(typeName);
            (enabled ? _enabledExtensions : _disabledExtensions).Add(typeName);
        }

        /// <summary>
        /// If extensions have not yet been loaded, examine all candidate assemblies
        /// and load them. Subsequent calls are ignored.
        /// </summary>
        /// <summary>
        /// Obsolete: does nothing, because extensions are installed when the service starts.
        /// </summary>
        [Obsolete("Extensions are installed when the engine is initialized. Remove this call. This method will be removed in 5.0.")]
        public void InstallExtensions()
        {
        }

        /// <summary>
        /// Get extension objects for all nodes of a given type
        /// </summary>
        /// <returns>An enumeration of T</returns>
        public IEnumerable<T> GetExtensions<T>() => _extensionManager.GetExtensions<T>();

        #endregion

        #region Class Properties and Methods

        /// <summary>
        /// Gets an enumeration of all extension points in the engine.
        /// </summary>
        /// <returns>An enumeration of ExtensionPoints. </returns>
        /// <remarks>This class property returns actual ExtensionPoints rather than the IExtensionPoint interface.</remarks>
        public IEnumerable<ExtensionPoint> ExtensionPoints => _extensionManager.ExtensionPoints;

        /// <summary>
        /// Gets an enumeration of all installed Extensions.
        /// </summary>
        /// <returns>An enumeration of ExtensionNodes</returns>
        /// <remarks>This class property returns actual ExtensionNodes rather than the IExtensionNode interface.</remarks>
        public IEnumerable<ExtensionNode> Extensions => _extensionManager.Extensions;

        /// <summary>
        /// Get an ExtensionPoint based on its unique identifying path.
        /// </summary>
        /// <remarks>This class method returns an actual ExtensionPoint rather than the IExtensionPoint interface.</remarks>
        public ExtensionPoint? GetExtensionPoint(string path)
        {
            return _extensionManager.GetExtensionPoint(path);
        }

        /// <summary>
        /// Get an enumeration of ExtensionNodes based on their identifying path.
        /// </summary>
        /// <remarks>This class method returns actual ExtensionNodes rather than the IExtensionNode interface.</remarks>
        public IEnumerable<ExtensionNode> GetExtensionNodes(string path)
        {
            foreach (var node in _extensionManager.GetExtensionNodes(path))
                yield return node;
        }

        /// <summary>
        /// Get all extension nodes of a given Type.
        /// </summary>
        /// <returns>An enumeration of ExtensionNodes for Type T.</returns>
        /// <remarks>This class method returns actual ExtensionNodes rather than the IExtensionNode interface.</remarks>
        public IEnumerable<ExtensionNode> GetExtensionNodes<T>() => _extensionManager.GetExtensionNodes<T>();

        #endregion

        #region IService Implementation

        public override void StartService()
        {
            base.StartService();

            try
            {
                _extensionManager.FindExtensionPoints(
                    Assembly.GetExecutingAssembly(),
                    typeof(ITestEngine).Assembly);

                var thisAssembly = Assembly.GetExecutingAssembly();
                _extensionManager.FindExtensionAssemblies(thisAssembly);

                foreach (string directory in _extensionDirectories)
                    _extensionManager.FindExtensionAssemblies(directory);

                // Every candidate is known now, so the best version of each can be installed.
                _extensionManager.InstallExtensions();

                Status = ServiceStatus.Started;
            }
            catch
            {
                Status = ServiceStatus.Error;
                throw;
            }
        }

        public override void StopService()
        {
            _extensionManager.Dispose();

            Status = ServiceStatus.Stopped;
        }

        #endregion
    }
}
