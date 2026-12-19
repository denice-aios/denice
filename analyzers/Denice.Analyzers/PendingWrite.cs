// Copyright (c) Denice.ai. All rights reserved.

using Microsoft.CodeAnalysis;

namespace Denice.Analyzers;

/// <summary>
/// A write into a <see cref="StoredSlot"/> as it is seen, read for its origins only at the compilation's end, once every
/// method's outputs (<see cref="MethodOutputs"/>) are known: the written value, or an origin already known (a positional
/// record parameter, a captured parameter), its type, and the class that wrote it when that is not the slot's holder.
/// </summary>
internal sealed class PendingWrite
{
    /// <summary>Initializes a new instance of the <see cref="PendingWrite"/> class.</summary>
    /// <param name="value">The written value, or null when <paramref name="origin"/> is known.</param>
    /// <param name="origin">The origin when it is already known.</param>
    /// <param name="valueType">The value's type, if it is an element put into a collection.</param>
    /// <param name="writer">The class that wrote it, when that is not the slot's holder.</param>
    public PendingWrite(IOperation? value, ValueOrigin? origin, ITypeSymbol? valueType, string? writer)
    {
        Value = value;
        Origin = origin;
        ValueType = valueType;
        Writer = writer;
    }

    /// <summary>Gets the written value, or null when <see cref="Origin"/> is known.</summary>
    public IOperation? Value { get; }

    /// <summary>Gets the origin when it is already known.</summary>
    public ValueOrigin? Origin { get; }

    /// <summary>Gets the value's type, if it is an element put into a collection.</summary>
    public ITypeSymbol? ValueType { get; }

    /// <summary>Gets the class that wrote the value, when that is not the slot's holder.</summary>
    public string? Writer { get; }
}
