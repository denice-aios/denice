// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>
/// What feeds one of DENICE's own playback streams: it receives the server's write requests on the mainloop's thread
/// (<see cref="IPulseAudio.StreamSetWriter"/>) and fills the server's buffer in place
/// (<see cref="IPulseAudio.StreamWriteInterleaved"/>). Neither member may throw into libpulse.
/// </summary>
internal interface IPulseStreamWriter
{
    /// <summary>The server asks for some bytes.</summary>
    /// <param name="stream">The stream.</param>
    /// <param name="bytes">The bytes asked for.</param>
    void WriteRequested(nint stream, int bytes);

    /// <summary>Fills the server's buffer, valid only for this call.</summary>
    /// <param name="interleaved">The interleaved float samples to write.</param>
    void Fill(Span<float> interleaved);
}
