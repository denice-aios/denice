// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;

namespace Denice.Desktop.Audio;

/// <summary>
/// The browser-audio redirection's trace seam, shared by every OS: the redirection and the macOS audio hooks report here,
/// and the registered <see cref="IRedirectionProbe"/> receives it. Normal runs register <see cref="NoRedirectionProbe"/>,
/// so every call returns at once and an interpolated message is never formatted (<see cref="TraceText"/>). It is never
/// called from the mixer's real-time thread.
/// </summary>
internal static class AudioTrace
{
    /// <summary>Gets a value indicating whether the registered probe observes anything.</summary>
    internal static bool IsOn => ServiceLookup.Get<IRedirectionProbe>().IsOn;

    /// <summary>Reports one event.</summary>
    /// <param name="text">The event.</param>
    internal static void Note(string text) => ServiceLookup.Get<IRedirectionProbe>().Note(text);

    /// <summary>Reports one event, formatted only when the probe is on.</summary>
    /// <param name="text">The event.</param>
    internal static void Note(ref TraceText text)
    {
        if (text.Text() is { } formatted)
        {
            Note(formatted);
        }
    }

    /// <summary>Adds to a named counter.</summary>
    /// <param name="name">The counter.</param>
    /// <param name="amount">The amount.</param>
    internal static void Count(string name, long amount = 1) => ServiceLookup.Get<IRedirectionProbe>().Count(name, amount);

    /// <summary>Adds to a named counter whose name is formatted only when the probe is on.</summary>
    /// <param name="name">The counter.</param>
    /// <param name="amount">The amount.</param>
    internal static void Count(ref TraceText name, long amount = 1)
    {
        if (name.Text() is { } formatted)
        {
            Count(formatted, amount);
        }
    }

    /// <summary>Reports one call on a native stream handle.</summary>
    /// <param name="handle">The handle.</param>
    /// <param name="call">The call.</param>
    /// <param name="detail">Its arguments, or null for a call that repeats run-length encoded.</param>
    internal static void Call(nint handle, string call, string? detail = null) => ServiceLookup.Get<IRedirectionProbe>().RecordCall(handle, call, detail);

    /// <summary>Reports one call on a native stream handle, its arguments formatted only when the probe is on.</summary>
    /// <param name="handle">The handle.</param>
    /// <param name="call">The call.</param>
    /// <param name="detail">Its arguments.</param>
    internal static void Call(nint handle, string call, ref TraceText detail)
    {
        if (detail.Text() is { } formatted)
        {
            Call(handle, call, formatted);
        }
    }

    /// <summary>Marks a native stream handle as one DENICE opened.</summary>
    /// <param name="handle">The handle.</param>
    internal static void OwnHandle(nint handle) => ServiceLookup.Get<IRedirectionProbe>().OwnHandle(handle);
}
