// Copyright (c) Denice.ai. All rights reserved.

using System.Diagnostics.CodeAnalysis;
using Denice.Composition;

namespace Denice.Abstractions.Contracts;

/// <summary>An opaque handle holding one operating system's data of type <typeparamref name="T"/>.</summary>
/// <typeparam name="T">The data's type.</typeparam>
/// <param name="Value">The handle's data.</param>
public abstract record Handle<T>([property: AllocationFree] T Value) : Handle
    where T : notnull
{
    /// <inheritdoc />
    public sealed override bool TryValue<TValue>([MaybeNullWhen(false)] out TValue value)
    {
        if (Value is TValue held)
        {
            value = held;
            return true;
        }

        value = default;
        return false;
    }
}
