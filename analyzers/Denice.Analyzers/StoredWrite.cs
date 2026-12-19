// Copyright (c) Denice.ai. All rights reserved.

using Microsoft.CodeAnalysis;

namespace Denice.Analyzers;

/// <summary>One value written into a <see cref="StoredSlot"/>: where it came from, and its type (the element's type when
/// it is added to a collection the slot holds).</summary>
internal sealed class StoredWrite
{
    /// <summary>Initializes a new instance of the <see cref="StoredWrite"/> class.</summary>
    /// <param name="origin">Where the value came from.</param>
    /// <param name="valueType">The value's type, if known.</param>
    public StoredWrite(ValueOrigin origin, ITypeSymbol? valueType)
    {
        Origin = origin;
        ValueType = valueType;
    }

    /// <summary>Gets where the value came from.</summary>
    public ValueOrigin Origin { get; }

    /// <summary>Gets the value's type, if known.</summary>
    public ITypeSymbol? ValueType { get; }
}
