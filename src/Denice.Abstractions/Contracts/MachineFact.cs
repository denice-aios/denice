// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>
/// One fact about the machine, whatever its value type: whether it has a value, and the reason when it is Unknown.
/// <see cref="MachineFact{T}"/> adds the value. Reads and formulas never guess: a value they cannot get is Unknown,
/// with the reason. The factories here are the one way an OS read turns into a fact.
/// </summary>
public abstract record MachineFact
{
    /// <summary>Initializes a new instance of the <see cref="MachineFact"/> class. Only <see cref="MachineFact{T}"/>
    /// derives from it.</summary>
    /// <param name="state">Whether the fact has a value.</param>
    /// <param name="reason">Why the fact is Unknown; <see langword="null"/> otherwise.</param>
    private protected MachineFact(MachineFactState state, string? reason)
    {
        State = state;
        Reason = reason;
    }

    /// <summary>Gets whether the fact has a value.</summary>
    public MachineFactState State { get; }

    /// <summary>Gets why the fact is Unknown; <see langword="null"/> otherwise.</summary>
    public string? Reason { get; }

    /// <summary>A text read: the trimmed text, or Unknown with the reason when there is none.</summary>
    /// <param name="value">The text read, or <see langword="null"/> when the read gave none.</param>
    /// <param name="reason">Why there is no value, for Unknown.</param>
    /// <returns>The fact.</returns>
    public static MachineFact<string> Text(string? value, string reason) =>
        value?.Trim() is { Length: > 0 } text ? new MachineFact<string>(text) : Unknown<string>(reason);

    /// <summary>A number read: the number, or Unknown with the reason when there is none.</summary>
    /// <param name="value">The number read, or <see langword="null"/> when the read gave none.</param>
    /// <param name="reason">Why there is no value, for Unknown.</param>
    /// <returns>The fact.</returns>
    public static MachineFact<int> Number(int? value, string reason) =>
        value is { } number ? new MachineFact<int>(number) : Unknown<int>(reason);

    /// <summary>Unknown, with the reason.</summary>
    /// <typeparam name="T">The fact's value type.</typeparam>
    /// <param name="reason">Why there is no value.</param>
    /// <returns>The fact.</returns>
    public static MachineFact<T> Unknown<T>(string reason)
        where T : notnull => new(MachineFactState.Unknown, reason);

    /// <summary>Does-not-apply: the system has no such value.</summary>
    /// <typeparam name="T">The fact's value type.</typeparam>
    /// <returns>The fact.</returns>
    public static MachineFact<T> NotApplicable<T>()
        where T : notnull => new(MachineFactState.NotApplicable, null);
}
