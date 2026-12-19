// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace Denice.Analyzers;

/// <summary>
/// The native owner table: every native library (or umbrella-library symbol family) mapped to its one owner. It answers
/// the three questions the native rules ask — who owns this library symbol, is this class the owner of this library, and
/// is this class any native owner at all. The production table is <see cref="NativeOwners.Table"/>; an analyzer takes a
/// table so its tests can run it against a fixture table.
/// </summary>
internal sealed class NativeOwnerTable
{
    /// <summary>Initializes a new instance of the <see cref="NativeOwnerTable"/> class.</summary>
    /// <param name="entries">The table's entries.</param>
    internal NativeOwnerTable(ImmutableArray<NativeOwnerEntry> entries)
    {
        Entries = entries;
    }

    /// <summary>Gets the table's entries.</summary>
    internal ImmutableArray<NativeOwnerEntry> Entries { get; }

    /// <summary>Resolves the one owner of <paramref name="symbol"/> in <paramref name="library"/>.</summary>
    /// <param name="library">The native library, as the import or load names it.</param>
    /// <param name="symbol">The entry point.</param>
    /// <returns>The owner, or <see langword="null"/> when the table has no row for it (no owner: banned everywhere).</returns>
    internal OwnerRow? Resolve(string library, string symbol)
    {
        foreach (NativeOwnerEntry entry in Entries)
        {
            if (entry.Covers(library, symbol))
            {
                return entry.Owner;
            }
        }

        return null;
    }

    /// <summary>
    /// Gets a value indicating whether <paramref name="enclosingType"/> owns any key of <paramref name="library"/> in its
    /// owner's assembly — the class a constant <c>NativeLibrary.Load</c> of that library is legal in.
    /// </summary>
    /// <param name="compilation">The compilation under analysis.</param>
    /// <param name="enclosingType">The type enclosing the load.</param>
    /// <param name="library">The library the load names.</param>
    /// <returns><see langword="true"/> when the type is an owner of the library.</returns>
    internal bool IsOwnerOfLibrary(Compilation compilation, INamedTypeSymbol? enclosingType, string library) =>
        Entries.Any(entry => string.Equals(entry.Library, library, StringComparison.Ordinal)
            && OwnerClass.IsRowOwner(compilation, enclosingType, entry.Owner));

    /// <summary>Gets a value indicating whether <paramref name="enclosingType"/> is the owner class of any entry.</summary>
    /// <param name="compilation">The compilation under analysis.</param>
    /// <param name="enclosingType">The type enclosing the native use.</param>
    /// <returns><see langword="true"/> when the type is a native owner class in its owner's assembly.</returns>
    internal bool IsAnyOwner(Compilation compilation, INamedTypeSymbol? enclosingType) =>
        Entries.Any(entry => OwnerClass.IsRowOwner(compilation, enclosingType, entry.Owner));

    /// <summary>
    /// Gets a value indicating whether a field may keep a native value for the whole process: a static or function-pointer
    /// field of a native owner class. Only a library handle (<see cref="NativeThings.IsLibraryLoad(IMethodSymbol)"/>) is
    /// kept there; the ownership rules (DN0109, DN0113) read this field test here alone and the value test there.
    /// </summary>
    /// <param name="compilation">The compilation under analysis.</param>
    /// <param name="field">The field.</param>
    /// <returns><see langword="true"/> when it does.</returns>
    internal bool KeepsForProcess(Compilation compilation, IFieldSymbol field) =>
        (field.IsStatic || field.Type is IFunctionPointerTypeSymbol) && IsAnyOwner(compilation, field.ContainingType);

    /// <summary>
    /// Gets a value indicating whether <paramref name="enclosingType"/> is the owner class of an entry whose row carries
    /// <see cref="OwnerRow.LoadsPackagedLibrary"/> — the only class a non-constant <c>NativeLibrary.Load</c> is legal in.
    /// </summary>
    /// <param name="compilation">The compilation under analysis.</param>
    /// <param name="enclosingType">The type enclosing the load.</param>
    /// <returns><see langword="true"/> when the type owns a packaged-library-loading row.</returns>
    internal bool IsPackagedLibraryLoader(Compilation compilation, INamedTypeSymbol? enclosingType) =>
        Entries.Any(entry => entry.Owner.LoadsPackagedLibrary && OwnerClass.IsRowOwner(compilation, enclosingType, entry.Owner));
}
