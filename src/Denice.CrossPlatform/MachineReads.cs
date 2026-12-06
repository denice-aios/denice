// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform;

/// <summary>
/// The one way each OS's system-information owner turns a raw read into a <see cref="MachineFact{T}"/>: a value it got,
/// or Unknown with the reason it got none, or does-not-apply where the system has no such value.
/// </summary>
internal static class MachineReads
{
    /// <summary>A text read: the trimmed text, or Unknown with the reason when there is none.</summary>
    /// <param name="value">The text read, or <see langword="null"/> when the read gave none.</param>
    /// <param name="reason">Why there is no value, for Unknown.</param>
    /// <returns>The fact.</returns>
    internal static MachineFact<string> Text(string? value, string reason) =>
        value?.Trim() is { Length: > 0 } text ? new MachineFact<string>(text) : Unknown<string>(reason);

    /// <summary>A number read: the number, or Unknown with the reason when there is none.</summary>
    /// <param name="value">The number read, or <see langword="null"/> when the read gave none.</param>
    /// <param name="reason">Why there is no value, for Unknown.</param>
    /// <returns>The fact.</returns>
    internal static MachineFact<int> Number(int? value, string reason) =>
        value is { } number ? new MachineFact<int>(number) : Unknown<int>(reason);

    /// <summary>Unknown, with the reason.</summary>
    /// <typeparam name="T">The fact's value type.</typeparam>
    /// <param name="reason">Why there is no value.</param>
    /// <returns>The fact.</returns>
    internal static MachineFact<T> Unknown<T>(string reason)
        where T : notnull => new(MachineFactState.Unknown, reason);

    /// <summary>Does-not-apply: the system has no such value.</summary>
    /// <typeparam name="T">The fact's value type.</typeparam>
    /// <returns>The fact.</returns>
    internal static MachineFact<T> NotApplicable<T>()
        where T : notnull => new(MachineFactState.NotApplicable, null);
}
