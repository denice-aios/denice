// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Linux.Browser;

/// <summary>
/// The libpulse state and flag values DENICE's mixer output and redirection compare against. DENICE's own libpulse
/// calls are IPulseAudio's (Denice.CrossPlatform.Linux.Native).
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "S6640", Justification = "Browser audio redirection: libpulse takes unmanaged structures and callbacks.")]
internal static partial class PulseNative
{
    /// <summary>PA_CONTEXT_READY.</summary>
    internal const int ContextReady = 4;

    /// <summary>PA_STREAM_READY.</summary>
    internal const int StreamReady = 2;

    /// <summary>PA_STREAM_ADJUST_LATENCY.</summary>
    internal const uint AdjustLatency = 0x2000;
}
