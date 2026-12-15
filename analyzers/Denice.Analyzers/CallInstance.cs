// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Analyzers;

/// <summary>
/// The instance a followed call (DN0109) runs the called body on: the receiver's objects, or the caller's own instance
/// for a lambda or local function.
/// </summary>
internal sealed class CallInstance
{
    /// <summary>Initializes a new instance of the <see cref="CallInstance"/> class.</summary>
    /// <param name="entity">The caller's entity for the instance, if any.</param>
    /// <param name="value">The objects the instance may be.</param>
    public CallInstance(FlowEntity? entity, PointsTo value)
    {
        Entity = entity;
        Value = value;
    }

    /// <summary>Gets the caller's entity for the instance, if any.</summary>
    public FlowEntity? Entity { get; }

    /// <summary>Gets the objects the instance may be.</summary>
    public PointsTo Value { get; }
}
