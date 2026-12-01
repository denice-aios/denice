// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>
/// What answers a browser engine's redirected libpulse calls (<see cref="IPulseRedirectionHost.Redirect"/>). The owner's
/// replacements translate each call's arguments, call the real function for every stream this target does not hold, and
/// ask this target, with no pointers, for everything else. Its members run on the engine's own threads (its PulseAudio
/// mainloop among them) and must not throw: a failure is recorded, never unwound into the engine.
/// </summary>
internal interface IPulseRedirectionTarget
{
    /// <summary>Gets the real function the engine looked up for a redirected name.</summary>
    /// <param name="name">The name.</param>
    /// <returns>The real function.</returns>
    nint Real(string name);

    /// <summary>The engine created a context (<c>pa_context_new</c>, passed through).</summary>
    /// <param name="context">The context.</param>
    /// <param name="api">Its mainloop API.</param>
    /// <param name="name">The client name.</param>
    void ContextCreated(nint context, nint api, string? name);

    /// <summary>The engine asked for the server information (<c>pa_context_get_server_info</c>).</summary>
    void ServerInfoRequested();

    /// <summary>The server information arrived; decides the sample rate the engine is told.</summary>
    /// <param name="serverRate">The server's rate.</param>
    /// <param name="channels">The server's channels.</param>
    /// <param name="defaultSink">The default sink's name.</param>
    /// <returns>The rate reported to the engine.</returns>
    uint ServerInfoArrived(uint serverRate, byte channels, string? defaultSink);

    /// <summary>The engine created a stream (<c>pa_stream_new</c> or <c>pa_stream_new_with_proplist</c>, passed through).</summary>
    /// <param name="stream">The stream, or zero when creation failed.</param>
    /// <param name="context">Its context.</param>
    /// <param name="name">Its name.</param>
    /// <param name="spec">Its sample specification.</param>
    void StreamCreated(nint stream, nint context, string? name, PulseSampleSpec spec);

    /// <summary>The engine set a stream's state or write callback.</summary>
    /// <param name="stream">The stream.</param>
    /// <param name="callback">The callback.</param>
    /// <param name="write">Whether it is the write callback.</param>
    /// <returns><see langword="true"/> when a held stream took it; otherwise the real stream gets it too.</returns>
    bool TakeCallback(nint stream, PulseCallback callback, bool write);

    /// <summary>The engine connects a playback stream (<c>pa_stream_connect_playback</c>).</summary>
    /// <param name="stream">The stream.</param>
    /// <param name="device">The device, or null for the default.</param>
    /// <param name="attributes">The buffer attributes, or null.</param>
    /// <param name="flags">The pa_stream_flags.</param>
    /// <returns>The result, or null when the real library connects it.</returns>
    int? ConnectPlayback(nint stream, string? device, PulseBufferAttributes? attributes, uint flags);

    /// <summary>The engine connects a record stream (<c>pa_stream_connect_record</c>), which the real library connects.</summary>
    /// <param name="stream">The stream.</param>
    /// <param name="device">The device, or null for the default.</param>
    void RecordConnecting(nint stream, string? device);

    /// <summary>Gets a value indicating whether this target holds a stream; every call on another goes to the real library.</summary>
    /// <param name="stream">The stream.</param>
    /// <returns>Whether the stream is held.</returns>
    bool Holds(nint stream);

    /// <summary>Gets a held stream's state (<c>pa_stream_get_state</c>).</summary>
    /// <param name="stream">The stream.</param>
    /// <returns>The pa_stream_state_t.</returns>
    int State(nint stream);

    /// <summary>Gets the bytes a held stream asks for when the engine leaves the size to it (<c>pa_stream_begin_write</c>).</summary>
    /// <param name="stream">The stream.</param>
    /// <returns>The bytes.</returns>
    int RequestBytes(nint stream);

    /// <summary>The engine wrote to a held stream (<c>pa_stream_write</c>).</summary>
    /// <param name="stream">The stream.</param>
    /// <param name="data">The interleaved samples.</param>
    /// <param name="offset">The seek offset.</param>
    /// <param name="seek">The pa_seek_mode.</param>
    /// <returns>Zero, or negative when the write failed.</returns>
    int Write(nint stream, ReadOnlySpan<byte> data, long offset, int seek);

    /// <summary>The engine corked or uncorked a held stream (<c>pa_stream_cork</c>).</summary>
    /// <param name="stream">The stream.</param>
    /// <param name="corked">Whether it is corked.</param>
    void Cork(nint stream, bool corked);

    /// <summary>The engine flushed a held stream (<c>pa_stream_flush</c>).</summary>
    /// <param name="stream">The stream.</param>
    void Flush(nint stream);

    /// <summary>Gets a held stream's latency (<c>pa_stream_get_latency</c>).</summary>
    /// <param name="stream">The stream.</param>
    /// <returns>The latency in microseconds, never negative.</returns>
    ulong LatencyMicroseconds(nint stream);

    /// <summary>Gets a held stream's device index (<c>pa_stream_get_device_index</c>).</summary>
    /// <param name="stream">The stream.</param>
    /// <returns>The index.</returns>
    uint DeviceIndex(nint stream);

    /// <summary>The engine disconnected a held stream (<c>pa_stream_disconnect</c>).</summary>
    /// <param name="stream">The stream.</param>
    void Disconnect(nint stream);

    /// <summary>The engine released a stream (<c>pa_stream_unref</c>), held or not; the real stream is released after.</summary>
    /// <param name="stream">The stream.</param>
    void Release(nint stream);

    /// <summary>A held stream's time event fired on the engine's mainloop.</summary>
    /// <param name="timeEvent">The time event.</param>
    /// <param name="userdata">The userdata the event was created with.</param>
    /// <returns>The microseconds until it fires again; zero leaves it stopped.</returns>
    ulong TimerFired(nint timeEvent, nint userdata);
}
