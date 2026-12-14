// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>
/// The libpulse state, format and flag values DENICE's own client (<see cref="PulseConnection"/>, <see cref="IPulseClient"/>)
/// and the test-only proof's speech sink compare against and pass. DENICE's own libpulse calls are
/// <see cref="IPulseAudio"/>'s.
/// </summary>
internal static class PulseNative
{
    /// <summary>PA_CONTEXT_READY.</summary>
    internal const int ContextReady = 4;

    /// <summary>PA_STREAM_READY.</summary>
    internal const int StreamReady = 2;

    /// <summary>PA_STREAM_FAILED.</summary>
    internal const int StreamFailed = 3;

    /// <summary>PA_SAMPLE_FLOAT32LE: DENICE's own streams are always 32-bit float.</summary>
    internal const int Float32 = 5;

    /// <summary>The rate of DENICE's own streams, the mixer's 48 kHz.</summary>
    internal const uint SampleRate = 48_000;

    /// <summary>PA_STREAM_ADJUST_LATENCY.</summary>
    internal const uint AdjustLatency = 0x2000;
}
