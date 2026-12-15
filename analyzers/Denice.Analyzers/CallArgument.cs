// Copyright (c) Denice.ai. All rights reserved.

using Microsoft.CodeAnalysis;

namespace Denice.Analyzers;

/// <summary>
/// The value a followed call (DN0109) binds to one parameter of the called body: the argument operation, the objects
/// it may be, and the caller's entity it names, which a <c>ref</c> or <c>out</c> parameter writes back to.
/// </summary>
internal sealed class CallArgument
{
    /// <summary>Initializes a new instance of the <see cref="CallArgument"/> class.</summary>
    /// <param name="operation">The argument, or the receiver of an extension method called on it.</param>
    /// <param name="value">The objects it may be.</param>
    /// <param name="entity">The caller's entity it names, if any.</param>
    public CallArgument(IOperation operation, PointsTo value, FlowEntity? entity)
    {
        Operation = operation;
        Value = value;
        Entity = entity;
    }

    /// <summary>Gets the argument, or the receiver of an extension method called on it.</summary>
    public IOperation Operation { get; }

    /// <summary>Gets the objects the argument may be.</summary>
    public PointsTo Value { get; }

    /// <summary>Gets the caller's entity the argument names, if any.</summary>
    public FlowEntity? Entity { get; }
}
