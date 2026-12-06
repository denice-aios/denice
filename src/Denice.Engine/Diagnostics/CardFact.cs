// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Engine.Diagnostics;

/// <summary>
/// One fact a Diagnostics card shows: its value, or the reason it is unknown. On the screen an unknown fact reads
/// "Unknown", with the reason in its tooltip and in the card's accessible name. A fact that does not apply is not sent.
/// </summary>
public sealed record CardFact
{
    /// <summary>Initializes a new instance of the <see cref="CardFact"/> class.</summary>
    /// <param name="value">The value, or null when it is unknown.</param>
    /// <param name="unknown">The reason it is unknown, or null when it has a value.</param>
    /// <exception cref="ArgumentException">Both or neither are given, or the one given is blank.</exception>
    public CardFact(string? value = null, string? unknown = null)
    {
        if ((value is null) == (unknown is null) || string.IsNullOrWhiteSpace(value ?? unknown))
        {
            throw new ArgumentException("A card fact is a value or the reason it is unknown: exactly one, and not blank.", value is null ? nameof(unknown) : nameof(value));
        }

        Value = value;
        Unknown = unknown;
    }

    /// <summary>Gets the value, or null when it is unknown.</summary>
    public string? Value { get; }

    /// <summary>Gets the reason the fact is unknown, or null when it has a value.</summary>
    public string? Unknown { get; }

    /// <summary>A fact with a value.</summary>
    /// <param name="value">The value.</param>
    /// <returns>The fact.</returns>
    public static CardFact Known(string value) => new(value, null);

    /// <summary>A fact that could not be read.</summary>
    /// <param name="reason">Why, in words the user can read.</param>
    /// <returns>The fact.</returns>
    public static CardFact Missing(string reason) => new(null, reason);
}
