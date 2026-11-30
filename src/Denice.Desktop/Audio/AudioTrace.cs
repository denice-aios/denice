// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Audio;

/// <summary>
/// The browser-audio redirection's trace seam, shared by every OS: the redirection and the macOS audio hooks report here,
/// and the <see cref="IRedirectionProbe"/> a proof or diagnostics build installs receives it. Normal builds install no
/// probe, so every call returns at once and an interpolated message is never formatted (<see cref="TraceText"/>). It is
/// never called from the mixer's real-time thread.
/// </summary>
internal static class AudioTrace
{
    private static IRedirectionProbe? probe;

    /// <summary>Gets a value indicating whether a probe is installed.</summary>
    internal static bool IsOn => Volatile.Read(ref probe) is not null;

    /// <summary>Installs the probe that receives the trace from now on.</summary>
    /// <param name="installed">The probe, or null to stop tracing.</param>
    internal static void Use(IRedirectionProbe? installed) => Volatile.Write(ref probe, installed);

    /// <summary>Reports one event.</summary>
    /// <param name="text">The event.</param>
    internal static void Note(string text) => Volatile.Read(ref probe)?.Note(text);

    /// <summary>Reports one event, formatted only when a probe is installed.</summary>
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
    internal static void Count(string name, long amount = 1) => Volatile.Read(ref probe)?.Count(name, amount);

    /// <summary>Adds to a named counter whose name is formatted only when a probe is installed.</summary>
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
    internal static void Call(nint handle, string call, string? detail = null) => Volatile.Read(ref probe)?.Call(handle, call, detail);

    /// <summary>Reports one call on a native stream handle, its arguments formatted only when a probe is installed.</summary>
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
    internal static void OwnHandle(nint handle) => Volatile.Read(ref probe)?.OwnHandle(handle);
}
