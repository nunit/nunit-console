// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Extensibility;

namespace NUnit.Engine.Services
{
    /// <summary>
    /// Copies the engine's extension points and nodes into the plain data types
    /// that IExtensionService gives runners. Each result is a snapshot: later
    /// changes to the point or node don't affect it.
    /// </summary>
    internal static class ExtensionInfoConverter
    {
        public static ExtensionPointInfo ToInfo(ExtensionPoint point) => new ExtensionPointInfo
        {
            Path = point.Path,
            Description = point.Description,
            TypeName = point.Type.FullName ?? point.Type.Name,
            Extensions = point.Extensions.Select(ToInfo).ToArray(),
        };

        public static ExtensionInfo ToInfo(ExtensionNode node) => new ExtensionInfo
        {
            TypeName = node.TypeName,
            Path = node.Path,
            Description = node.Description,
            Enabled = node.Enabled,
            Status = ToInfoStatus(node.Status),
            Error = node.Exception is null ? null : $"{node.Exception.GetType().FullName}: {node.Exception.Message}",
            AssemblyPath = node.AssemblyPath,
            AssemblyVersion = node.AssemblyVersion,
            AssemblyTargetFramework = node.AssemblyTargetFramework,
            Properties = node.PropertyNames.ToDictionary(
                name => name,
                name => (IReadOnlyList<string>)node.GetValues(name).ToArray()),
        };

        private static ExtensionInfoStatus ToInfoStatus(ExtensionStatus status) => status switch
        {
            ExtensionStatus.Unloaded => ExtensionInfoStatus.Unloaded,
            ExtensionStatus.Loaded => ExtensionInfoStatus.Loaded,
            ExtensionStatus.Error => ExtensionInfoStatus.Error,
            ExtensionStatus.Unknown => ExtensionInfoStatus.Unknown,
            _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unrecognized extension status"),
        };
    }
}
