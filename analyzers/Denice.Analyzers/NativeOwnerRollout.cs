// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace Denice.Analyzers;

/// <summary>
/// The per-assembly enforcement switch for the native owner table (DN0101's six native-use shapes) and DN0105 (unsafe
/// code), in the <c>IsEnforced</c> pattern: every assembly is enforced except one listed here with <see cref="IsEnforced"/>
/// off. Every listed assembly is now switched on: the per-OS libraries and the per-OS spec test assembly reach native code
/// only through their <c>*.Native</c> and <c>*.Hardware</c> owners (steps 4 and 10), so nothing anywhere can regress. An
/// assembly is switched by setting its <see cref="IsEnforced"/>, never by editing the rules.
/// </summary>
internal sealed class NativeOwnerRollout
{
    private NativeOwnerRollout(string assemblyName, bool isEnforced)
    {
        AssemblyName = assemblyName;
        IsEnforced = isEnforced;
    }

    /// <summary>Gets the assemblies whose switch is set, each with its state.</summary>
    internal static ImmutableArray<NativeOwnerRollout> All { get; } = ImmutableArray.Create(
        new NativeOwnerRollout(CrossPlatformBoundary.MacOsName, isEnforced: true),
        new NativeOwnerRollout(CrossPlatformBoundary.MacOsHardwareName, isEnforced: true),
        new NativeOwnerRollout(CrossPlatformBoundary.WindowsName, isEnforced: true),
        new NativeOwnerRollout(CrossPlatformBoundary.WindowsHardwareName, isEnforced: true),
        new NativeOwnerRollout(CrossPlatformBoundary.LinuxName, isEnforced: true),
        new NativeOwnerRollout(CrossPlatformBoundary.LinuxHardwareName, isEnforced: true),
        new NativeOwnerRollout(CrossPlatformBoundary.RootName + TestAssembly.TestAssemblySuffix, isEnforced: true));

    /// <summary>Gets the exact assembly name this switch belongs to.</summary>
    internal string AssemblyName { get; }

    /// <summary>Gets a value indicating whether the native owner table and DN0105 are enforced in this assembly now.</summary>
    internal bool IsEnforced { get; }

    /// <summary>
    /// Gets a value indicating whether the native owner table and DN0105 are enforced in <paramref name="compilation"/>:
    /// <see langword="true"/> unless its assembly's switch is off.
    /// </summary>
    /// <param name="compilation">The compilation under analysis.</param>
    /// <returns>Whether the native rules apply to the compilation.</returns>
    internal static bool IsEnforcedIn(Compilation compilation) =>
        All.FirstOrDefault(rollout => string.Equals(rollout.AssemblyName, compilation.AssemblyName, StringComparison.Ordinal))
            ?.IsEnforced ?? true;
}
