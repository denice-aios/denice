// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>
/// What consumes one of DENICE's own record streams: it is told on the mainloop's thread that samples arrived
/// (<see cref="IPulseAudio.StreamSetReader"/>) and receives each held fragment in place
/// (<see cref="IPulseAudio.StreamDrain"/>). Neither member may throw into libpulse.
/// </summary>
internal interface IPulseStreamReader
{
    /// <summary>Samples arrived on the stream.</summary>
    /// <param name="stream">The stream.</param>
    void ReadAvailable(nint stream);

    /// <summary>One fragment, valid only for this call.</summary>
    /// <param name="data">The fragment's bytes; empty for a hole in the stream.</param>
    /// <param name="bytes">The fragment's size, a hole's included.</param>
    void Captured(ReadOnlySpan<byte> data, int bytes);
}
