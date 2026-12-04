// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>
/// One fact about the machine: a value, or Unknown with the reason it has none, or does-not-apply (not shown). Reads
/// and formulas never guess: a value they cannot get is Unknown, with the reason.
/// </summary>
/// <typeparam name="T">The fact's value type.</typeparam>
public sealed record MachineFact<T>
    where T : notnull
{
    /// <summary>Initializes a new instance of the <see cref="MachineFact{T}"/> class with a value.</summary>
    /// <param name="value">The fact's value.</param>
    public MachineFact(T value)
    {
        ArgumentNullException.ThrowIfNull(value);
        State = MachineFactState.Known;
        Value = value;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="MachineFact{T}"/> class with no value: Unknown with the reason, or
    /// does-not-apply with none.
    /// </summary>
    /// <param name="state"><see cref="MachineFactState.Unknown"/> or <see cref="MachineFactState.NotApplicable"/>.</param>
    /// <param name="reason">Why there is no value: required for Unknown, and <see langword="null"/> for
    /// does-not-apply.</param>
    /// <exception cref="ArgumentException">The state is Known, Unknown has no reason, or does-not-apply has one.</exception>
    public MachineFact(MachineFactState state, string? reason)
    {
        bool unknown = state == MachineFactState.Unknown && !string.IsNullOrWhiteSpace(reason);
        bool notApplicable = state == MachineFactState.NotApplicable && reason is null;
        if (!unknown && !notApplicable)
        {
            throw new ArgumentException("A fact with no value is Unknown with a reason, or does-not-apply with none.", nameof(state));
        }

        State = state;
        Reason = reason;
    }

    /// <summary>Gets whether the fact has a value.</summary>
    public MachineFactState State { get; }

    /// <summary>Gets the value when <see cref="State"/> is <see cref="MachineFactState.Known"/>; otherwise the
    /// default.</summary>
    public T? Value { get; }

    /// <summary>Gets why the fact is Unknown; <see langword="null"/> otherwise.</summary>
    public string? Reason { get; }
}
