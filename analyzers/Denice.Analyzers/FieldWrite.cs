// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using Microsoft.CodeAnalysis;

namespace Denice.Analyzers;

/// <summary>
/// One value a body writes into a <see cref="StoredSlot"/>, as the ownership facts (<see cref="OwnershipFacts"/>) keep it
/// until the compilation's end: the objects the ownership analysis takes the value to be in the writing body, or an origin
/// already known (a positional record parameter, a captured primary-constructor parameter); the value's type when it is
/// an element put into a collection the slot holds; and the class that wrote it when that is not the slot's holder.
/// </summary>
internal sealed class FieldWrite
{
    /// <summary>Initializes a new instance of the <see cref="FieldWrite"/> class for a value a body writes.</summary>
    /// <param name="body">The writing body.</param>
    /// <param name="value">The objects the value may be.</param>
    /// <param name="valueType">The value's type, if it is an element put into a collection.</param>
    /// <param name="writer">The class that wrote it, when that is not the slot's holder.</param>
    /// <param name="isConstant">Whether the written expression is a constant raw value (<see cref="NativeThings.IsConstantRaw"/>).</param>
    public FieldWrite(OwnershipBody body, PointsTo value, ITypeSymbol? valueType, string? writer, bool isConstant = false)
    {
        IsConstant = isConstant;
        Body = body;
        Value = value;
        ValueType = valueType;
        Writer = writer;
    }

    /// <summary>Initializes a new instance of the <see cref="FieldWrite"/> class for a value whose origin is known.</summary>
    /// <param name="origin">The origin.</param>
    /// <param name="valueType">The value's type.</param>
    public FieldWrite(ValueOrigin origin, ITypeSymbol valueType)
    {
        Origin = origin;
        ValueType = valueType;
        Value = PointsTo.Unknown;
    }

    /// <summary>Gets a value indicating whether the written expression is a constant raw value: a sentinel such as
    /// <c>(nint)(-1)</c> or <c>new IntPtr(-1)</c>, the compiler's folded constants included.</summary>
    public bool IsConstant { get; }

    /// <summary>Gets the writing body, or null when the origin is known.</summary>
    public OwnershipBody? Body { get; }

    /// <summary>Gets the objects the written value may be.</summary>
    public PointsTo Value { get; }

    /// <summary>Gets the origin when it is known without reading a body.</summary>
    public ValueOrigin? Origin { get; }

    /// <summary>Gets the value's type, if it is an element put into a collection.</summary>
    public ITypeSymbol? ValueType { get; }

    /// <summary>Gets the class that wrote the value, when that is not the slot's holder.</summary>
    public string? Writer { get; }

    /// <summary>Gets or sets where the value came from, once the facts have read it at the compilation's end.</summary>
    public IReadOnlyList<ValueOrigin> Origins { get; set; } = System.Array.Empty<ValueOrigin>();
}
