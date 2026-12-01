// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;

namespace Denice.Analyzers;

/// <summary>
/// One key of the native owner table and its owner. The key is a native library as a P/Invoke or a
/// <c>NativeLibrary.Load</c> names it — or, for an umbrella OS library (libc, libSystem, kernel32), that library plus one
/// symbol family. Each key has exactly one <see cref="OwnerRow"/>: one owner interface in one assembly.
/// </summary>
internal readonly struct NativeOwnerEntry
{
    private NativeOwnerEntry(string library, ImmutableHashSet<string> symbols, OwnerRow owner)
    {
        Library = library;
        Symbols = symbols;
        Owner = owner;
    }

    /// <summary>Gets the native library, exactly as the import or load names it.</summary>
    internal string Library { get; }

    /// <summary>Gets the symbol family this entry owns within <see cref="Library"/>; empty means the whole library.</summary>
    internal ImmutableHashSet<string> Symbols { get; }

    /// <summary>Gets the one owner of this key.</summary>
    internal OwnerRow Owner { get; }

    /// <summary>Builds an entry that owns every symbol of a library.</summary>
    /// <param name="library">The native library.</param>
    /// <param name="owner">The library's owner.</param>
    /// <returns>The entry.</returns>
    internal static NativeOwnerEntry WholeLibrary(string library, OwnerRow owner) =>
        new(library, ImmutableHashSet<string>.Empty, owner);

    /// <summary>Builds an entry that owns one symbol family of an umbrella library.</summary>
    /// <param name="library">The umbrella native library.</param>
    /// <param name="owner">The family's owner.</param>
    /// <param name="symbols">The entry points in the family.</param>
    /// <returns>The entry.</returns>
    internal static NativeOwnerEntry Family(string library, OwnerRow owner, params string[] symbols) =>
        new(library, ImmutableHashSet.Create(StringComparer.Ordinal, symbols), owner);

    /// <summary>Gets a value indicating whether this entry's key covers <paramref name="symbol"/> of <paramref name="library"/>.</summary>
    /// <param name="library">The native library.</param>
    /// <param name="symbol">The entry point.</param>
    /// <returns><see langword="true"/> when the library matches and the entry owns the whole library or the symbol's family.</returns>
    internal bool Covers(string library, string symbol) =>
        string.Equals(Library, library, StringComparison.Ordinal) && (Symbols.IsEmpty || Symbols.Contains(symbol));
}
