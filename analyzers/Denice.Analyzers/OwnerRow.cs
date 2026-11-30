// Copyright (c) Denice.ai. All rights reserved.

using Microsoft.CodeAnalysis;

namespace Denice.Analyzers;

/// <summary>
/// One owner of a raw primitive or a native library: the interface whose implementing class may make the raw call, and
/// the assembly gate that class must compile into. The one row type shared by the consolidated owner rule (DN0011, through
/// <see cref="OwnedPrimitive"/>) and the native owner table (<see cref="NativeOwners"/>, through
/// <see cref="NativeOwnerEntry"/>), so "an owner is an interface plus the assembly it lives in" is spelled once.
/// <see cref="OwnerClass.IsRowOwner"/> applies it.
/// </summary>
internal readonly struct OwnerRow
{
    private OwnerRow(string ownerNamespace, string name, Func<Compilation, bool> gate, bool loadsPackagedLibrary)
    {
        Namespace = ownerNamespace;
        Name = name;
        Gate = gate;
        LoadsPackagedLibrary = loadsPackagedLibrary;
    }

    /// <summary>Gets the owning interface's namespace.</summary>
    internal string Namespace { get; }

    /// <summary>Gets the owning interface's simple name.</summary>
    internal string Name { get; }

    /// <summary>Gets the assembly gate the owner class must compile into.</summary>
    internal Func<Compilation, bool> Gate { get; }

    /// <summary>
    /// Gets a value indicating whether the owner loads a packaged library by a path it computes at run time (the GStreamer
    /// and Chromium owners), so its <c>NativeLibrary.Load</c> may take a non-constant argument. Every other owner's load must
    /// name its own library as a constant. Always <see langword="false"/> for a DN0011 row.
    /// </summary>
    internal bool LoadsPackagedLibrary { get; }

    /// <summary>Builds an owner row.</summary>
    /// <param name="ownerNamespace">The owning interface's namespace.</param>
    /// <param name="name">The owning interface's simple name.</param>
    /// <param name="gate">The assembly gate the owner class must compile into.</param>
    /// <returns>The row.</returns>
    internal static OwnerRow Of(string ownerNamespace, string name, Func<Compilation, bool> gate) =>
        new(ownerNamespace, name, gate, loadsPackagedLibrary: false);

    /// <summary>Builds an owner row whose owner loads a packaged library by a run-time path.</summary>
    /// <param name="ownerNamespace">The owning interface's namespace.</param>
    /// <param name="name">The owning interface's simple name.</param>
    /// <param name="gate">The assembly gate the owner class must compile into.</param>
    /// <returns>The row, carrying <see cref="LoadsPackagedLibrary"/>.</returns>
    internal static OwnerRow LoadingPackagedLibrary(string ownerNamespace, string name, Func<Compilation, bool> gate) =>
        new(ownerNamespace, name, gate, loadsPackagedLibrary: true);
}
