// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using System.Linq;

namespace Denice.Analyzers;

/// <summary>
/// What DN0109's flow analysis knows at one point of a method: the objects each tracked entity may point to, and
/// whether each disposable object is disposed. Two paths merge entry by entry; an entry one path lacks merges, as in
/// CA2000, with the entity's default value (points-to) or is kept as it is (dispose state).
/// </summary>
internal sealed class OwnershipState
{
    /// <summary>Initializes a new instance of the <see cref="OwnershipState"/> class with nothing known.</summary>
    public OwnershipState()
    {
        Values = new Dictionary<FlowEntity, PointsTo>();
        Disposal = new Dictionary<ObjectLocation, DisposeState>();
    }

    private OwnershipState(Dictionary<FlowEntity, PointsTo> values, Dictionary<ObjectLocation, DisposeState> disposal)
    {
        Values = values;
        Disposal = disposal;
    }

    /// <summary>Gets the objects each tracked entity may point to.</summary>
    public Dictionary<FlowEntity, PointsTo> Values { get; }

    /// <summary>Gets whether each disposable object is disposed.</summary>
    public Dictionary<ObjectLocation, DisposeState> Disposal { get; }

    /// <summary>Returns whether two states know the same.</summary>
    /// <param name="first">One state.</param>
    /// <param name="second">The other state.</param>
    /// <returns><see langword="true"/> when they are equal.</returns>
    public static bool AreEqual(OwnershipState first, OwnershipState second) =>
        SameEntries(first.Values, second.Values) && SameEntries(first.Disposal, second.Disposal);

    /// <summary>Merges the states two paths bring to the same point.</summary>
    /// <param name="first">One state.</param>
    /// <param name="second">The other state.</param>
    /// <param name="defaultOf">The default value of an entity, for an entry only one path has.</param>
    /// <returns>The merged state.</returns>
    public static OwnershipState Merge(OwnershipState first, OwnershipState second, Func<FlowEntity, PointsTo> defaultOf)
    {
        var values = new Dictionary<FlowEntity, PointsTo>();
        foreach (KeyValuePair<FlowEntity, PointsTo> entry in first.Values)
        {
            values[entry.Key] = second.Values.TryGetValue(entry.Key, out PointsTo? other)
                ? PointsTo.Merge(entry.Value, other)
                : MergeWithDefault(entry.Key, entry.Value, defaultOf);
        }

        foreach (KeyValuePair<FlowEntity, PointsTo> entry in second.Values.Where(entry => !first.Values.ContainsKey(entry.Key)))
        {
            values[entry.Key] = MergeWithDefault(entry.Key, entry.Value, defaultOf);
        }

        var disposal = new Dictionary<ObjectLocation, DisposeState>(first.Disposal);
        foreach (KeyValuePair<ObjectLocation, DisposeState> entry in second.Disposal)
        {
            disposal[entry.Key] = disposal.TryGetValue(entry.Key, out DisposeState? existing) ? DisposeState.Merge(existing, entry.Value) : entry.Value;
        }

        return new OwnershipState(values, disposal);
    }

    /// <summary>Returns a copy that can change without changing this state.</summary>
    /// <returns>The copy.</returns>
    public OwnershipState Clone() =>
        new(new Dictionary<FlowEntity, PointsTo>(Values), new Dictionary<ObjectLocation, DisposeState>(Disposal));

    private static PointsTo MergeWithDefault(FlowEntity entity, PointsTo value, Func<FlowEntity, PointsTo> defaultOf) =>
        entity.Symbol is Microsoft.CodeAnalysis.IFieldSymbol { HasConstantValue: true } or Microsoft.CodeAnalysis.ILocalSymbol { HasConstantValue: true }
            ? value
            : PointsTo.Merge(value, defaultOf(entity));

    private static bool SameEntries<TKey, TValue>(Dictionary<TKey, TValue> first, Dictionary<TKey, TValue> second)
        where TKey : notnull
        where TValue : IEquatable<TValue> =>
        first.Count == second.Count
        && first.All(entry => second.TryGetValue(entry.Key, out TValue? other) && entry.Value.Equals(other));
}
