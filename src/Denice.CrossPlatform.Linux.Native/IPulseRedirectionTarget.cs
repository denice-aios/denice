// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>
/// What answers a browser engine's redirected libpulse calls (<see cref="IPulseRedirectionHost.Install"/>), with no
/// pointers. Streams and contexts are the owner's handles: one handle per engine stream for its whole life, and handles
/// for the same object are equal, so the target may key by them. A stream the target does not take over at
/// <see cref="ConnectPlayback"/> goes to the real library and reaches the target again only at <see cref="Release"/>.
/// Members run on the engine's threads (its mainloop among them) and must not throw: a failure is recorded, never unwound
/// into the engine.
/// </summary>
public interface IPulseRedirectionTarget
{
    /// <summary>The image looked up a name through its patched dlsym.</summary>
    /// <param name="name">The name, or null.</param>
    /// <param name="redirected">Whether the image received a replacement.</param>
    void SymbolLookedUp(string? name, bool redirected);

    /// <summary>The engine created a context (<c>pa_context_new</c>, passed through).</summary>
    /// <param name="context">The context.</param>
    /// <param name="name">The client name.</param>
    void ContextCreated(Handle context, string? name);

    /// <summary>The engine asked for the server information (<c>pa_context_get_server_info</c>).</summary>
    void ServerInfoRequested();

    /// <summary>The server information arrived; decides the sample rate the engine is told.</summary>
    /// <param name="serverRate">The server's rate.</param>
    /// <param name="channels">The server's channels.</param>
    /// <param name="defaultSink">The default sink's name.</param>
    /// <returns>The rate reported to the engine.</returns>
    uint ServerInfoArrived(uint serverRate, byte channels, string? defaultSink);

    /// <summary>The engine created a stream (<c>pa_stream_new</c> or <c>pa_stream_new_with_proplist</c>, passed through); its direction is not known yet.</summary>
    /// <param name="stream">The stream.</param>
    /// <param name="context">Its context.</param>
    /// <param name="name">Its name.</param>
    /// <param name="format">Its sample specification.</param>
    void StreamCreated(Handle stream, Handle context, string? name, PulseStreamFormat format);

    /// <summary>
    /// The engine connects a playback stream (<c>pa_stream_connect_playback</c>). When the target takes it (zero), the owner
    /// silences the real stream's callbacks, starts offering write requests on the engine's mainloop, and reports the
    /// stream ready to the engine.
    /// </summary>
    /// <param name="stream">The stream.</param>
    /// <param name="device">The device, or null for the default.</param>
    /// <param name="buffer">The buffer lengths, or null.</param>
    /// <param name="flags">The pa_stream_flags.</param>
    /// <returns>Null when the real library connects it; zero when the target took it; negative when the connect failed.</returns>
    int? ConnectPlayback(Handle stream, string? device, PulseBufferLengths? buffer, uint flags);

    /// <summary>The engine connects a record stream (<c>pa_stream_connect_record</c>), which the real library connects.</summary>
    /// <param name="stream">The stream.</param>
    /// <param name="device">The device, or null for the default.</param>
    void RecordConnecting(Handle stream, string? device);

    /// <summary>Gets a taken stream's state (<c>pa_stream_get_state</c>).</summary>
    /// <param name="stream">The stream.</param>
    /// <returns>The pa_stream_state_t.</returns>
    int State(Handle stream);

    /// <summary>Gets the bytes a taken stream asks for when the engine leaves the size to it (<c>pa_stream_begin_write</c>).</summary>
    /// <param name="stream">The stream.</param>
    /// <returns>The bytes.</returns>
    int RequestBytes(Handle stream);

    /// <summary>
    /// A tick on the engine's mainloop: the bytes to ask the engine for now, or zero when the stream is corked, not ready,
    /// or its queue holds its target. Called up to <see cref="PulseRequestPacing.RequestsPerTick"/> times per tick while the
    /// engine has a write callback; each nonzero answer is one write request the engine answers (through
    /// <see cref="Write"/>) before the next call.
    /// </summary>
    /// <param name="stream">The stream.</param>
    /// <returns>The bytes, or zero.</returns>
    int WriteRequestBytes(Handle stream);

    /// <summary>The engine wrote to a taken stream (<c>pa_stream_write</c>).</summary>
    /// <param name="stream">The stream.</param>
    /// <param name="data">The interleaved samples, valid only for this call.</param>
    /// <param name="offset">The seek offset.</param>
    /// <param name="seek">The pa_seek_mode.</param>
    /// <returns>Zero, or negative when the write failed.</returns>
    int Write(Handle stream, ReadOnlySpan<byte> data, long offset, int seek);

    /// <summary>The engine corked or uncorked a taken stream (<c>pa_stream_cork</c>).</summary>
    /// <param name="stream">The stream.</param>
    /// <param name="corked">Whether it is corked.</param>
    void Cork(Handle stream, bool corked);

    /// <summary>The engine flushed a taken stream (<c>pa_stream_flush</c>).</summary>
    /// <param name="stream">The stream.</param>
    void Flush(Handle stream);

    /// <summary>Gets a taken stream's latency (<c>pa_stream_get_latency</c>).</summary>
    /// <param name="stream">The stream.</param>
    /// <returns>The latency in microseconds, never negative.</returns>
    ulong LatencyMicroseconds(Handle stream);

    /// <summary>Gets a taken stream's device index (<c>pa_stream_get_device_index</c>).</summary>
    /// <param name="stream">The stream.</param>
    /// <returns>The index.</returns>
    uint DeviceIndex(Handle stream);

    /// <summary>The engine disconnected a taken stream (<c>pa_stream_disconnect</c>); the owner has stopped its ticks.</summary>
    /// <param name="stream">The stream.</param>
    void Disconnect(Handle stream);

    /// <summary>The engine released a stream (<c>pa_stream_unref</c>), taken or not; the real stream is released after.</summary>
    /// <param name="stream">The stream.</param>
    void Release(Handle stream);

    /// <summary>
    /// The owner could not do its part of a redirected call (for example, a stream's mainloop is unknown, so no write
    /// request can be delivered); the message says what. Must not throw.
    /// </summary>
    /// <param name="failure">The failure.</param>
    /// <returns><see langword="true"/> when it was recorded; <see langword="false"/> for a fatal runtime failure, which is let through.</returns>
    bool Failed(Exception failure);
}
