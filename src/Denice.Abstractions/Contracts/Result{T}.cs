// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>
/// Either a value (<see cref="Ok{T}"/>) or the reason there is none (<see cref="Refused{T}"/>): a refusal is returned,
/// never thrown.
/// </summary>
/// <typeparam name="T">The value's type.</typeparam>
public abstract record Result<T>
{
    /// <summary>Initializes a new instance of the <see cref="Result{T}"/> class. Only <see cref="Ok{T}"/> and
    /// <see cref="Refused{T}"/> derive from it.</summary>
    private protected Result()
    {
    }

    /// <summary>Hands the value or the reason to the matching function.</summary>
    /// <typeparam name="TOut">What both functions make.</typeparam>
    /// <param name="ok">Called with the value.</param>
    /// <param name="refused">Called with the reason.</param>
    /// <returns>What the called function made.</returns>
    public abstract TOut Match<TOut>(Func<T, TOut> ok, Func<string, TOut> refused);
}
