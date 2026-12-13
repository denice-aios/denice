// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Audio;

/// <summary>
/// What a proof or diagnostics build observes of the browser-audio redirection (core-layering design §7): the events and
/// counters the redirection and the macOS audio hooks report through <see cref="AudioTrace"/>. It is a registered service:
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

    /// <summary>Receives one call on a native stream handle, for the handle's call sequence.</summary>
    /// <param name="handle">The handle.</param>
    /// <param name="name">The function called.</param>
    /// <param name="detail">Its arguments, or null for a call that repeats run-length encoded.</param>
    void RecordCall(nint handle, string name, string? detail);

    /// <summary>Marks a native stream handle as one DENICE opened.</summary>
    /// <param name="handle">The handle.</param>
    void OwnHandle(nint handle);
}
