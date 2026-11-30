// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Analyzers;

/// <summary>
/// The production native owner table (core-layering design §2, replacing <see cref="DesktopNativeInterop"/>'s named
/// lists): each native library — or, for an umbrella OS library, each symbol family — maps to one owner interface in one
/// assembly, and only that owner may call it. Each operating system's rows live in its own partial file
/// (<c>NativeOwners.MacOS.cs</c>, <c>NativeOwners.Windows.cs</c>, <c>NativeOwners.Linux.cs</c>, and the shared
/// <c>NativeOwners.Posix.cs</c>), so the per-OS workers that land owners each edit only their own file; the shared desktop
/// core's one row is in <c>NativeOwners.Desktop.cs</c>. The rows are read by DN0101 (the six native-use shapes) and DN0105
/// (unsafe code) wherever <see cref="NativeOwnerRollout"/> enforces them.
/// </summary>
internal static partial class NativeOwners
{
    /// <summary>Gets the production table, built once from every operating system's rows.</summary>
    internal static NativeOwnerTable Table { get; } =
        new(MacOsEntries().AddRange(WindowsEntries()).AddRange(LinuxEntries()).AddRange(PosixEntries()).AddRange(DesktopEntries()));

    /// <summary>Resolves the one owner of <paramref name="symbol"/> in <paramref name="library"/> in the production table.</summary>
    /// <param name="library">The native library, as the import or load names it.</param>
    /// <param name="symbol">The entry point.</param>
    /// <returns>The owner, or <see langword="null"/> when the library has no row (no owner: banned everywhere).</returns>
    internal static OwnerRow? Resolve(string library, string symbol) => Table.Resolve(library, symbol);

    /// <summary>Builds the row of the per-OS system-information owner (<c>IPlatformSystem</c>, design §6) in
    /// <paramref name="assemblyName"/>.</summary>
    /// <param name="assemblyName">The per-OS assembly the owner class compiles into.</param>
    /// <returns>The owner row.</returns>
    private static OwnerRow PlatformSystemIn(string assemblyName) => OwnerRow.Of(
        ContractInterfaces.PlatformSystem[0].Namespace,
        ContractInterfaces.PlatformSystem[0].Name,
        OwnerClass.InAssembly(assemblyName));
}
