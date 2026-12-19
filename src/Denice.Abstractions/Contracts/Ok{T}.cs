// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>A <see cref="Result{T}"/> that holds a value.</summary>
/// <typeparam name="T">The value's type.</typeparam>
/// <param name="Value">The value.</param>
public sealed record Ok<T>(T Value) : Result<T>
{
    /// <inheritdoc />
    public override TOut Match<TOut>(Func<T, TOut> ok, Func<string, TOut> refused)
    {
        ArgumentNullException.ThrowIfNull(ok);
        ArgumentNullException.ThrowIfNull(refused);
        return ok(Value);
    }
}
