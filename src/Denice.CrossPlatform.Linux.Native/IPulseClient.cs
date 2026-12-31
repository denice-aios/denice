// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>
/// DENICE's own PulseAudio client: a threaded mainloop with a ready context, and 48 kHz float32 playback streams on it.
/// Like Chromium's client it never autospawns a server. Each wait polls every few milliseconds, bounded by five seconds on
/// the given clock. Stream callbacks run on the mainloop's thread.
/// </summary>
public interface IPulseClient
{
    /// <summary>Connects to the default server and waits until the context is ready.</summary>
    /// <param name="clientName">The client name the server shows.</param>
    /// <param name="clock">The clock the wait is bounded by.</param>
    /// <returns>The connection, owned by the caller, or <see langword="null"/> when libpulse is not installed, the server
    /// refuses or fails, or it is not ready in time.</returns>
    IPulseConnection? Connect(string clientName, TimeProvider clock);

    /// <summary>
    /// Opens a float32 playback stream on the default sink with latency adjustment, waits until it is ready, then fills it:
    /// each server write request is split into fills of at most <see cref="PulsePlayback.MaximumFramesPerFill"/> frames,
    /// each written into the server's own buffer. A stream that does not become ready is closed again before this throws.
    /// </summary>
    /// <param name="connection">The connection.</param>
    /// <param name="playback">The stream's name, channels and buffer lengths.</param>
    /// <param name="source">What fills each request.</param>
    /// <param name="clock">The clock the wait is bounded by.</param>
    /// <returns>The stream.</returns>
    /// <exception cref="InvalidOperationException">The stream could not connect or failed; the message names the state and the context error.</exception>
    /// <exception cref="TimeoutException">The stream did not settle within five seconds.</exception>
    Handle OpenPlayback(IPulseConnection connection, PulsePlayback playback, IPulsePlaybackSource source, TimeProvider clock);

    /// <summary>Disconnects and releases a stream; its callbacks stop.</summary>
    /// <param name="stream">The stream.</param>
    void CloseStream(Handle stream);

    /// <summary>
    /// Gets the frames the server has accepted from a stream: each successful write into the server's buffer adds its frames.
    /// A fill, or a write the server refused, adds nothing. Read from any thread.
    /// </summary>
    /// <param name="stream">The stream.</param>
    /// <returns>The frames accepted since the stream was opened.</returns>
    long AcceptedFrames(Handle stream);
}
