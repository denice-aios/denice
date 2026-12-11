// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>A <see cref="Result{T}"/> that holds the reason there is no value.</summary>
/// <typeparam name="T">The type the value would have had.</typeparam>
/// <param name="Problem">Why there is no value, in words a person can act on.</param>
public sealed record Refused<T>(string Problem) : Result<T>
{
    /// <inheritdoc />
    public override TOut Match<TOut>(Func<T, TOut> ok, Func<string, TOut> refused)
    {
        ArgumentNullException.ThrowIfNull(ok);
        ArgumentNullException.ThrowIfNull(refused);
        return refused(Problem);
    }
}
