// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace Denice.Analyzers;

/// <summary>
/// The objects a reference may point to at one point of an analyzed method (DN0109), with what is known about it being
/// null: a set of <see cref="ObjectLocation"/>s, or an unknown set, or the l-values an l-value flow capture names. Merging
/// two values follows CA2000's points-to domain: known sets unite, anything merged with unknown is unknown, and more than
/// twenty possible objects become unknown.
/// </summary>
internal sealed class PointsTo : IEquatable<PointsTo>
{
    private const int LocationThreshold = 20;

    private PointsTo(PointsToKind kind, NullState nullState, ImmutableHashSet<ObjectLocation> locations, ImmutableHashSet<IOperation> captures)
    {
        Kind = kind;
        NullState = nullState;
        Locations = locations;
        Captures = captures;
    }

    /// <summary>Gets the value of a reference not yet assigned.</summary>
    public static PointsTo Undefined { get; } = Special(PointsToKind.Undefined, NullState.Undefined);

    /// <summary>Gets the value on a path a null check rules out.</summary>
    public static PointsTo Invalid { get; } = Special(PointsToKind.Invalid, NullState.Invalid);

    /// <summary>Gets an unknown reference.</summary>
    public static PointsTo Unknown { get; } = Special(PointsToKind.Unknown, NullState.MaybeNull);

    /// <summary>Gets an unknown reference known to be null.</summary>
    public static PointsTo UnknownNull { get; } = Special(PointsToKind.UnknownNull, NullState.Null);

    /// <summary>Gets an unknown reference known not to be null.</summary>
    public static PointsTo UnknownNotNull { get; } = Special(PointsToKind.UnknownNotNull, NullState.NotNull);

    /// <summary>Gets the value of a constant or a value type, which points to no object.</summary>
    public static PointsTo NoLocation { get; } = new(PointsToKind.Known, NullState.NotNull, ImmutableHashSet.Create(ObjectLocation.None), ImmutableHashSet<IOperation>.Empty);

    /// <summary>Gets the null reference.</summary>
    public static PointsTo NullLocation { get; } = new(PointsToKind.Known, NullState.Null, ImmutableHashSet.Create(ObjectLocation.Null), ImmutableHashSet<IOperation>.Empty);

    /// <summary>Gets what kind of value this is.</summary>
    public PointsToKind Kind { get; }

    /// <summary>Gets what is known about the reference being null.</summary>
    public NullState NullState { get; }

    /// <summary>Gets the objects the reference may point to, for a known value.</summary>
    public ImmutableHashSet<ObjectLocation> Locations { get; }

    /// <summary>Gets the l-values an l-value flow capture names.</summary>
    public ImmutableHashSet<IOperation> Captures { get; }

    /// <summary>Makes the value of a reference to one object.</summary>
    /// <param name="location">The object.</param>
    /// <param name="mayBeNull">Whether the reference may also be null.</param>
    /// <returns>The value.</returns>
    public static PointsTo To(ObjectLocation location, bool mayBeNull) =>
        new(PointsToKind.Known, mayBeNull ? NullState.MaybeNull : NullState.NotNull, ImmutableHashSet.Create(location), ImmutableHashSet<IOperation>.Empty);

    /// <summary>Makes the value of an l-value flow capture.</summary>
    /// <param name="captured">The l-value.</param>
    /// <returns>The value.</returns>
    public static PointsTo ToCapture(IOperation captured) =>
        new(PointsToKind.Captures, NullState.NotNull, ImmutableHashSet<ObjectLocation>.Empty, ImmutableHashSet.Create(captured));

    /// <summary>Merges the values two paths bring to the same point.</summary>
    /// <param name="first">One value.</param>
    /// <param name="second">The other value.</param>
    /// <returns>The merged value.</returns>
    public static PointsTo Merge(PointsTo first, PointsTo second)
    {
        if (first.Equals(second))
        {
            return first;
        }

        return MergeSpecial(first, second) ?? MergeUnknown(first, second) ?? MergeKnown(first, second);
    }

    /// <summary>Returns the value with null ruled out.</summary>
    /// <returns>The value.</returns>
    public PointsTo MakeNonNull()
    {
        if (NullState == NullState.NotNull)
        {
            return this;
        }

        ImmutableHashSet<ObjectLocation> locations = Locations.Where(location => !location.IsNull).ToImmutableHashSet();
        return locations.IsEmpty ? UnknownNotNull : Create(locations, NullState.NotNull);
    }

    /// <summary>Returns the value known to be null.</summary>
    /// <returns>The value.</returns>
    public PointsTo MakeNull()
    {
        if (NullState == NullState.Null)
        {
            return this;
        }

        return Locations.IsEmpty ? UnknownNull : new PointsTo(PointsToKind.Known, NullState.Null, Locations, Captures);
    }

    /// <summary>Returns the value that may be null.</summary>
    /// <returns>The value.</returns>
    public PointsTo MakeMayBeNull()
    {
        if (NullState == NullState.MaybeNull)
        {
            return this;
        }

        return Locations.IsEmpty ? Unknown : new PointsTo(PointsToKind.Known, NullState.MaybeNull, Locations, Captures);
    }

    /// <inheritdoc />
    public bool Equals(PointsTo? other) =>
        other is not null
        && (ReferenceEquals(this, other)
            || (Kind == other.Kind && NullState == other.NullState && Locations.SetEquals(other.Locations) && Captures.SetEquals(other.Captures)));

    /// <inheritdoc />
    public override bool Equals(object? obj) => Equals(obj as PointsTo);

    /// <inheritdoc />
    public override int GetHashCode()
    {
        var hash = ((int)Kind * 31) + (int)NullState;
        foreach (ObjectLocation location in Locations)
        {
            hash ^= location.GetHashCode();
        }

        return hash;
    }

    private static PointsTo Special(PointsToKind kind, NullState nullState) =>
        new(kind, nullState, ImmutableHashSet<ObjectLocation>.Empty, ImmutableHashSet<IOperation>.Empty);

    private static PointsTo Create(ImmutableHashSet<ObjectLocation> locations, NullState nullState)
    {
        if (locations.Count > LocationThreshold)
        {
            return nullState switch
            {
                NullState.Null => UnknownNull,
                NullState.NotNull => UnknownNotNull,
                _ => Unknown,
            };
        }

        if (locations.Count == 1 && locations.Single().IsNull)
        {
            return NullLocation;
        }

        return locations.Count == 1 && locations.Single().IsNone ? NoLocation : new PointsTo(PointsToKind.Known, nullState, locations, ImmutableHashSet<IOperation>.Empty);
    }

    private static PointsTo? MergeSpecial(PointsTo first, PointsTo second)
    {
        if (first.Kind == PointsToKind.Invalid)
        {
            return second.Kind == PointsToKind.Undefined ? Unknown : second;
        }

        if (second.Kind == PointsToKind.Invalid)
        {
            return first.Kind == PointsToKind.Undefined ? Unknown : first;
        }

        if (first.Kind == PointsToKind.Undefined)
        {
            return second;
        }

        return second.Kind == PointsToKind.Undefined ? first : null;
    }

    private static PointsTo? MergeUnknown(PointsTo first, PointsTo second)
    {
        if (first.Kind == PointsToKind.Unknown || second.Kind == PointsToKind.Unknown)
        {
            return Unknown;
        }

        return MergeUnknownKnownNull(first, second, PointsToKind.UnknownNull, NullState.Null, UnknownNull)
            ?? MergeUnknownKnownNull(first, second, PointsToKind.UnknownNotNull, NullState.NotNull, UnknownNotNull);
    }

    private static PointsTo? MergeUnknownKnownNull(PointsTo first, PointsTo second, PointsToKind kind, NullState state, PointsTo sameState)
    {
        if (first.Kind == kind)
        {
            return second.NullState == state ? sameState : Unknown;
        }

        if (second.Kind == kind)
        {
            return first.NullState == state ? sameState : Unknown;
        }

        return null;
    }

    private static PointsTo MergeKnown(PointsTo first, PointsTo second)
    {
        if (first.Kind == PointsToKind.Captures)
        {
            return new PointsTo(PointsToKind.Captures, NullState.NotNull, ImmutableHashSet<ObjectLocation>.Empty, first.Captures.Union(second.Captures));
        }

        return Create(first.Locations.Union(second.Locations), MergeNullState(first.NullState, second.NullState));
    }

    private static NullState MergeNullState(NullState first, NullState second)
    {
        if (first == second)
        {
            return first;
        }

        if (first is NullState.Invalid or NullState.Undefined)
        {
            return second;
        }

        return second is NullState.Invalid or NullState.Undefined ? first : NullState.MaybeNull;
    }
}
