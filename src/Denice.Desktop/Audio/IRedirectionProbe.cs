// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.Desktop.Audio;

/// <summary>
/// What a proof or diagnostics build observes of the browser-audio redirection (core-layering design §7): the events and
/// counters the redirection and the macOS audio hooks report through <see cref="IAudioTrace"/>. It is a registered service:
/// normal runs register <see cref="NoRedirectionProbe"/>, which is off, and a proof or diagnostics run swaps in its own.
/// It is never called from the mixer's real-time thread.
/// </summary>
public interface IRedirectionProbe
{
    /// <summary>Gets a value indicating whether the probe observes anything; when off, no trace message is formatted.</summary>
    bool IsOn => true;

    /// <summary>Receives one event.</summary>
    /// <param name="text">The event.</param>
    void Note(string text);

    /// <summary>Adds to a named counter.</summary>
    /// <param name="name">The counter.</param>
    /// <param name="amount">The amount.</param>
    void Count(string name, long amount);

    /// <summary>Receives one call on a native stream, for the stream's call sequence.</summary>
    /// <param name="stream">The stream, as the OS code that owns it hands it on; only that OS's code reads it back.</param>
    /// <param name="name">The function called.</param>
    /// <param name="detail">Its arguments, or null for a call that repeats run-length encoded.</param>
    void RecordCall(Handle stream, string name, string? detail);

    /// <summary>Marks a native stream as one DENICE opened.</summary>
    /// <param name="stream">The stream.</param>
    void OwnHandle(Handle stream);
}
