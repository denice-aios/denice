// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>
/// What fills one of DENICE's own playback streams (<see cref="IPulseClient.OpenPlayback"/>), on the mainloop's thread.
/// </summary>
public interface IPulsePlaybackSource
{
    /// <summary>Fills one part of a server write request in the server's own buffer, valid only for this call.</summary>
    /// <param name="interleaved">The interleaved float samples to write: whole frames, at most the playback's maximum per fill.</param>
    void Fill(Span<float> interleaved);

    /// <summary>
    /// An exception escaped a write request; it is offered here instead of unwinding into libpulse. Must not throw.
    /// </summary>
    /// <param name="failure">The exception.</param>
    /// <returns><see langword="true"/> when it was recorded; <see langword="false"/> for a fatal runtime failure, which is let through.</returns>
    bool Failed(Exception failure);
}
