// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;
using Microsoft.CodeAnalysis;

namespace Denice.Analyzers;

/// <summary>
/// Whether one disposable object is disposed at one point of an analyzed method (DN0109), with the operations that
/// disposed it or carried it out of the method. Merging two paths follows CA2000's dispose domain: disposed on one path
/// and not on the other is "maybe disposed", not disposed on one path and escaped on the other is "not disposed or
/// escaped", and a path a null check rules out leaves the other path's state.
/// </summary>
internal sealed class DisposeState : IEquatable<DisposeState>
{
    private DisposeState(DisposeKind kind, ImmutableHashSet<IOperation> operations)
    {
        Kind = kind;
        Operations = operations;
    }

    /// <summary>Gets the state of an object that needs no disposing.</summary>
    public static DisposeState NotDisposable { get; } = new(DisposeKind.NotDisposable, ImmutableHashSet<IOperation>.Empty);

    /// <summary>Gets the state of an object a null check rules out on this path.</summary>
    public static DisposeState Invalid { get; } = new(DisposeKind.Invalid, ImmutableHashSet<IOperation>.Empty);

    /// <summary>Gets the state of an object not yet disposed.</summary>
    public static DisposeState NotDisposed { get; } = new(DisposeKind.NotDisposed, ImmutableHashSet<IOperation>.Empty);

    /// <summary>Gets the state of an object whose state is unknown.</summary>
    public static DisposeState Unknown { get; } = new(DisposeKind.Unknown, ImmutableHashSet<IOperation>.Empty);

    /// <summary>Gets the kind of state.</summary>
    public DisposeKind Kind { get; }

    /// <summary>Gets the operations that disposed the object or carried it out of the method.</summary>
    public ImmutableHashSet<IOperation> Operations { get; }

    /// <summary>Merges the states two paths bring to the same point.</summary>
    /// <param name="first">One state.</param>
    /// <param name="second">The other state.</param>
    /// <returns>The merged state.</returns>
    public static DisposeState Merge(DisposeState first, DisposeState second)
    {
        if (first.Kind == DisposeKind.Invalid)
        {
            return second;
        }

        if (second.Kind == DisposeKind.Invalid)
        {
            return first;
        }

        if (first.Kind == DisposeKind.NotDisposable || second.Kind == DisposeKind.NotDisposable)
        {
            return NotDisposable;
        }

        if (first.Kind == DisposeKind.Unknown || second.Kind == DisposeKind.Unknown)
        {
            return Unknown;
        }

        if (first.Kind == DisposeKind.NotDisposed && second.Kind == DisposeKind.NotDisposed)
        {
            return NotDisposed;
        }

        return new DisposeState(MergedKind(first.Kind, second.Kind), first.Operations.Union(second.Operations));
    }

    /// <summary>Returns the state after an operation carries the object out of the method.</summary>
    /// <param name="escaping">The escaping operation.</param>
    /// <returns>The state.</returns>
    public static DisposeState EscapedBy(IOperation escaping) => new(DisposeKind.Escaped, ImmutableHashSet.Create(escaping));

    /// <summary>Returns the state after one more operation disposes the object.</summary>
    /// <param name="disposing">The disposing operation.</param>
    /// <returns>The state.</returns>
    public DisposeState WithDisposing(IOperation disposing) => new(DisposeKind.Disposed, Operations.Add(disposing));

    /// <inheritdoc />
    public bool Equals(DisposeState? other) =>
        other is not null && (ReferenceEquals(this, other) || (Kind == other.Kind && Operations.SetEquals(other.Operations)));

    /// <inheritdoc />
    public override bool Equals(object? obj) => Equals(obj as DisposeState);

    /// <inheritdoc />
    public override int GetHashCode() => ((int)Kind * 397) ^ Operations.Count;

    private static DisposeKind MergedKind(DisposeKind first, DisposeKind second)
    {
        if (first == second)
        {
            return first;
        }

        if (first == DisposeKind.MaybeDisposed || second == DisposeKind.MaybeDisposed)
        {
            return DisposeKind.MaybeDisposed;
        }

        if (first == DisposeKind.Disposed || second == DisposeKind.Disposed)
        {
            // Disposed with escaped stays disposed; disposed with not disposed (or not disposed or escaped) is maybe.
            DisposeKind other = first == DisposeKind.Disposed ? second : first;
            return other == DisposeKind.Escaped ? DisposeKind.Disposed : DisposeKind.MaybeDisposed;
        }

        // The remaining pairs mix not disposed, escaped and not disposed or escaped.
        return DisposeKind.NotDisposedOrEscaped;
    }
}
