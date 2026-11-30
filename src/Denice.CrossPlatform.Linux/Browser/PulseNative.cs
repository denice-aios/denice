// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Linux.Browser;

/// <summary>
/// The libpulse state and flag values DENICE's mixer output and redirection compare against. DENICE's own libpulse
/// calls are IPulseAudio's (Denice.CrossPlatform.Linux.Native).
/// </summary>
internal static class PulseNative
{
    /// <summary>PA_CONTEXT_READY.</summary>
    internal const int ContextReady = 4;

    /// <summary>PA_STREAM_READY.</summary>
    internal const int StreamReady = 2;

    /// <summary>PA_STREAM_ADJUST_LATENCY.</summary>
    internal const uint AdjustLatency = 0x2000;
}
