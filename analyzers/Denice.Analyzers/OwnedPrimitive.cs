// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;
using Microsoft.CodeAnalysis;

namespace Denice.Analyzers;

/// <summary>
/// The owners a raw OS/CLR primitive resolves to: one <see cref="OwnerRow"/> per owning interface, each carrying the
/// assembly gate its implementing class compiles into. Empty <see cref="Rows"/> means the primitive has NO owner and is
/// banned everywhere (the stream/drive/watcher types, a directory-side <c>Move</c>) until an interface is deliberately
/// grown for it. This is what the consolidated owner rule (DN0011) hands to
/// <see cref="OwnerClass.IsOwnerOfAny"/>;
/// its rows are the same type the native owner table uses.
/// </summary>
internal readonly struct OwnedPrimitive
{
    private OwnedPrimitive(ImmutableArray<OwnerRow> rows)
    {
        Rows = rows;
    }

    /// <summary>Gets a primitive with no owner: never exempt anywhere, so always reported.</summary>
    internal static OwnedPrimitive BannedEverywhere { get; } = new(ImmutableArray<OwnerRow>.Empty);

    /// <summary>Gets the owner rows; empty means banned everywhere (no owner).</summary>
    internal ImmutableArray<OwnerRow> Rows { get; }

    /// <summary>
    /// Builds an owned primitive from its owner rows, each carrying its own assembly gate — for a primitive whose owners
    /// live in different assemblies (process launching: the Linux helper owner and the test-helpers process owner).
    /// </summary>
    /// <param name="rows">The owner rows; never empty (an ownerless primitive is <see cref="BannedEverywhere"/>).</param>
    /// <returns>The owned primitive.</returns>
    internal static OwnedPrimitive OwnedByRows(ImmutableArray<OwnerRow> rows) => new(rows);

    /// <summary>
    /// Builds an owned primitive whose owning interface(s) all live behind one assembly gate — one row per interface, each
    /// with that gate.
    /// </summary>
    /// <param name="owners">The owning interface(s) whose implementing class is exempt.</param>
    /// <param name="gate">The assembly gate the owner class must compile into.</param>
    /// <returns>The owned primitive.</returns>
    internal static OwnedPrimitive OwnedBy(
        ImmutableArray<(string Namespace, string Name)> owners, Func<Compilation, bool> gate)
    {
        ImmutableArray<OwnerRow>.Builder rows = ImmutableArray.CreateBuilder<OwnerRow>(owners.Length);
        foreach ((string ownerNamespace, string name) in owners)
        {
            rows.Add(OwnerRow.Of(ownerNamespace, name, gate));
        }

        return new OwnedPrimitive(rows.MoveToImmutable());
    }
}
