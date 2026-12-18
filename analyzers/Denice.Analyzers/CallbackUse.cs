// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Analyzers;

/// <summary>
/// One use a native callback makes of one of its native values, as the callback hand-off report (DN0117) reads it: how it
/// is classified, what the use is, and the managed receiver it reaches, when it reaches one.
/// </summary>
internal sealed class CallbackUse
{
    private CallbackUse(CallbackHandoffKind kind, string detail, string? receiver)
    {
        Kind = kind;
        Detail = detail;
        Receiver = receiver;
    }

    /// <summary>Gets how the use is classified.</summary>
    public CallbackHandoffKind Kind { get; }

    /// <summary>Gets what the use is, as the report names it.</summary>
    public string Detail { get; }

    /// <summary>Gets the managed method, interface, delegate, field or static slot the raw value reaches, for a use kept
    /// inside the owner or leaking to managed code; null otherwise.</summary>
    public string? Receiver { get; }

    /// <summary>Returns a use that stays at the native boundary.</summary>
    /// <param name="detail">What the use is.</param>
    /// <returns>The use.</returns>
    public static CallbackUse AtBoundary(string detail) => new(CallbackHandoffKind.StaysAtBoundary, detail, null);

    /// <summary>Returns a use that converts the value to a managed value.</summary>
    /// <param name="detail">What converts it.</param>
    /// <returns>The use.</returns>
    public static CallbackUse Converted(string detail) => new(CallbackHandoffKind.Converted, detail, null);

    /// <summary>Returns a use the check cannot classify.</summary>
    /// <param name="why">Why it cannot.</param>
    /// <returns>The use.</returns>
    public static CallbackUse NotClassified(string why) => new(CallbackHandoffKind.NotClassified, why, null);

    /// <summary>Returns a use that hands the raw value to a managed receiver: kept inside the owner class when the receiver
    /// is in it, leaking to managed code otherwise.</summary>
    /// <param name="insideOwner">Whether the receiver is a method of the callback's owner class.</param>
    /// <param name="how">How it is handed (for example, <c>passed raw to</c>).</param>
    /// <param name="receiver">The receiver.</param>
    /// <returns>The use.</returns>
    public static CallbackUse HandedTo(bool insideOwner, string how, string receiver) =>
        new(insideOwner ? CallbackHandoffKind.KeptInsideOwner : CallbackHandoffKind.LeaksToManagedCode, how + " '" + receiver + "'", receiver);
}
