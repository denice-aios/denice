// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace Denice.Analyzers;

/// <summary>
/// The per-assembly enforcement switch for the native owner table (DN0101's six native-use shapes) and DN0105 (unsafe
/// code), in the <c>IsEnforced</c> pattern: every assembly is enforced except the ones listed here with
/// <see cref="IsEnforced"/> off. The assemblies listed off are the ones that still hold native code outside owners today —
/// each per-OS library and the per-OS spec test assembly whose unsafe
/// tests move to the owners' safe APIs later — and they keep <see cref="DesktopNativeInterop"/> until their owners land.
/// An assembly is switched on by setting its <see cref="IsEnforced"/>, never by editing the rules; every assembly with no
/// native code, and every <c>*.Native</c> owner assembly (<c>Denice.CrossPlatform.MacOS.Native</c>,
/// <c>Denice.CrossPlatform.Windows.Native</c>, <c>Denice.CrossPlatform.Linux.Native</c>), is enforced by default,
/// so nothing there can regress. <c>Denice.CrossPlatform.MacOS.Hardware</c>, <c>Denice.CrossPlatform.Windows.Hardware</c>
/// and <c>Denice.CrossPlatform.Linux.Hardware</c> are switched on: their adapters are the owners of their rows in <see cref="NativeOwners"/> (step 4).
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
        new NativeOwnerRollout(CrossPlatformBoundary.MacOsName, isEnforced: false),
        new NativeOwnerRollout(CrossPlatformBoundary.MacOsHardwareName, isEnforced: true),
        new NativeOwnerRollout(CrossPlatformBoundary.WindowsName, isEnforced: false),
        new NativeOwnerRollout(CrossPlatformBoundary.WindowsHardwareName, isEnforced: true),
        new NativeOwnerRollout(CrossPlatformBoundary.LinuxName, isEnforced: false),
        new NativeOwnerRollout(CrossPlatformBoundary.LinuxHardwareName, isEnforced: true),
        new NativeOwnerRollout(CrossPlatformBoundary.RootName + TestAssembly.TestAssemblySuffix, isEnforced: false));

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
