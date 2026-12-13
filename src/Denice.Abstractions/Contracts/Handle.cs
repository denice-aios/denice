// Copyright (c) Denice.ai. All rights reserved.

using System.Diagnostics.CodeAnalysis;

namespace Denice.Abstractions.Contracts;

/// <summary>
/// An opaque handle to data that only one operating system's code can read. Shared code passes it on without looking
/// inside; the OS code that made it reads its data back with <see cref="TryValue{T}"/>.
/// </summary>
public abstract record Handle
{
    /// <summary>Initializes a new instance of the <see cref="Handle"/> class. Only <see cref="Handle{T}"/> derives from
    /// it.</summary>
    private protected Handle()
    {
    }

    /// <summary>Reads the handle's data as the type the OS code that made it gave it.</summary>
    /// <typeparam name="T">The data's type.</typeparam>
    /// <param name="value">The handle's data, when it is a <typeparamref name="T"/>.</param>
    /// <returns><see langword="true"/> when the handle holds a <typeparamref name="T"/>; otherwise <see langword="false"/>.</returns>
    public abstract bool TryValue<T>([MaybeNullWhen(false)] out T value)
        where T : notnull;
}
