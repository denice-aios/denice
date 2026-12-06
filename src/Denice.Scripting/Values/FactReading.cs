// Copyright (c) Denice.ai. All rights reserved.

using System;

namespace Denice.Scripting.Values;

/// <summary>
/// One fact as a script reads it: its value, or Unknown with the reason it has none. A missing value reads "Unknown",
/// with the reason; in a script, a fact with no value fails its step with that reason.
/// </summary>
public sealed class FactReading
{
    private FactReading(ScriptValue? value, string? reason)
    {
        Value = value;
        Reason = reason;
    }

    /// <summary>Gets the value, or <see langword="null"/> when the fact is Unknown.</summary>
    public ScriptValue? Value { get; }

    /// <summary>Gets why the fact is Unknown, or <see langword="null"/> when it has a value.</summary>
    public string? Reason { get; }

    /// <summary>Makes the reading of a fact with a value.</summary>
    /// <param name="value">The value.</param>
    /// <returns>The reading.</returns>
    public static FactReading Known(ScriptValue value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return new FactReading(value, reason: null);
    }

    /// <summary>Makes the reading of a fact with no value.</summary>
    /// <param name="reason">Why it has none, as a whole sentence.</param>
    /// <returns>The reading.</returns>
    public static FactReading Unknown(string reason)
    {
        ArgumentException.ThrowIfNullOrEmpty(reason);
        return new FactReading(value: null, reason);
    }

    /// <summary>Reads the value a script step needs.</summary>
    /// <param name="reading">The reading.</param>
    /// <param name="name">The fact's name, named in the reason.</param>
    /// <returns>The value.</returns>
    /// <exception cref="ScriptStepException">The fact is Unknown; the reason says why.</exception>
    public static ScriptValue ValueOf(FactReading reading, string name)
    {
        ArgumentNullException.ThrowIfNull(reading);
        return reading.Value ?? throw new ScriptStepException($"The fact {name} is Unknown: {reading.Reason}");
    }
}
