// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.Desktop.Audio;

/// <summary>
/// The browser-audio redirection's trace seam, shared by every OS: the redirection and the macOS audio hooks report here,
/// and the registered <see cref="IRedirectionProbe"/> receives it (<see cref="AudioTrace"/>). While the probe is off, every
/// call returns at once and an interpolated message is never formatted (<see cref="TraceText"/>). It is never called from
/// the mixer's real-time thread.
/// </summary>
public interface IAudioTrace
{
    /// <summary>Gets a value indicating whether the registered probe observes anything.</summary>
    bool IsOn { get; }

    /// <summary>Reports one event.</summary>
    /// <param name="text">The event.</param>
    void Note(string text);

    /// <summary>Reports one event, formatted only when the probe is on.</summary>
    /// <param name="text">The event.</param>
    void Note(ref TraceText text);

    /// <summary>Adds to a named counter.</summary>
    /// <param name="name">The counter.</param>
    /// <param name="amount">The amount.</param>
    void Count(string name, long amount = 1);

    /// <summary>Adds to a named counter whose name is formatted only when the probe is on.</summary>
    /// <param name="name">The counter.</param>
    /// <param name="amount">The amount.</param>
    void Count(ref TraceText name, long amount = 1);

    /// <summary>Reports one call on a native stream.</summary>
    /// <param name="stream">The stream.</param>
    /// <param name="name">The function called.</param>
    /// <param name="detail">Its arguments, or null for a call that repeats run-length encoded.</param>
    void RecordCall(Handle stream, string name, string? detail = null);

    /// <summary>Reports one call on a native stream, its arguments formatted only when the probe is on.</summary>
    /// <param name="stream">The stream.</param>
    /// <param name="name">The function called.</param>
    /// <param name="detail">Its arguments.</param>
    void RecordCall(Handle stream, string name, ref TraceText detail);

    /// <summary>Marks a native stream as one DENICE opened.</summary>
    /// <param name="stream">The stream.</param>
    void OwnHandle(Handle stream);
}
