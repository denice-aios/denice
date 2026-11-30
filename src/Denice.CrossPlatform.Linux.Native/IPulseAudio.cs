// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>
/// DENICE's own PulseAudio client (<c>libpulse</c>), the wall clock libpulse schedules on (libc <c>gettimeofday</c>) and the
/// native environment the audio clients Chromium loads read their server addresses from (libc <c>setenv</c>): the one
/// owner of these in the native owner table. The imports resolve through the runtime's own library loading, not
/// through libcef.so's redirected <c>dlsym</c>, so they always reach the real library. Each call is one libpulse function
/// with the same arguments; callbacks are unmanaged function addresses with their userdata.
/// </summary>
internal interface IPulseAudio
{
    /// <summary>
    /// Gets the wall-clock time libpulse's mainloop time events are due at, later by some microseconds. libpulse compares a
    /// time event against gettimeofday (its own pa_gettimeofday), so this reads the same clock.
    /// </summary>
    /// <param name="later">Microseconds to add; zero for now.</param>
    /// <returns>The time.</returns>
    /// <exception cref="InvalidOperationException">gettimeofday failed.</exception>
    PulseTimeValue Now(ulong later);

    /// <summary>
    /// Sets a variable in the native environment (libc <c>setenv</c>, overwriting), which the native audio clients loaded
    /// into this process read: libspeechd, for one, reads SPEECHD_ADDRESS there, not in the managed environment.
    /// </summary>
    /// <param name="name">The variable.</param>
    /// <param name="value">Its value.</param>
    /// <exception cref="InvalidOperationException">setenv failed.</exception>
    void SetEnvironment(string name, string value);

    /// <summary>Creates a threaded mainloop (<c>pa_threaded_mainloop_new</c>).</summary>
    /// <returns>The mainloop.</returns>
    /// <exception cref="DllNotFoundException">libpulse is not installed.</exception>
    nint MainloopNew();

    /// <summary>Frees a stopped mainloop (<c>pa_threaded_mainloop_free</c>).</summary>
    /// <param name="mainloop">The mainloop.</param>
    void MainloopFree(nint mainloop);

    /// <summary>Starts the mainloop's thread (<c>pa_threaded_mainloop_start</c>).</summary>
    /// <param name="mainloop">The mainloop.</param>
    /// <returns>Negative on failure.</returns>
    int MainloopStart(nint mainloop);

    /// <summary>Stops the mainloop's thread (<c>pa_threaded_mainloop_stop</c>).</summary>
    /// <param name="mainloop">The mainloop.</param>
    void MainloopStop(nint mainloop);

    /// <summary>Locks the mainloop (<c>pa_threaded_mainloop_lock</c>).</summary>
    /// <param name="mainloop">The mainloop.</param>
    void MainloopLock(nint mainloop);

    /// <summary>Unlocks the mainloop (<c>pa_threaded_mainloop_unlock</c>).</summary>
    /// <param name="mainloop">The mainloop.</param>
    void MainloopUnlock(nint mainloop);

    /// <summary>Signals the mainloop's waiters (<c>pa_threaded_mainloop_signal</c>).</summary>
    /// <param name="mainloop">The mainloop.</param>
    /// <param name="waitForAccept">Whether to wait until a waiter accepts.</param>
    void MainloopSignal(nint mainloop, int waitForAccept);

    /// <summary>Gets the mainloop's abstract API (<c>pa_threaded_mainloop_get_api</c>).</summary>
    /// <param name="mainloop">The mainloop.</param>
    /// <returns>The API.</returns>
    nint MainloopGetApi(nint mainloop);

    /// <summary>Creates a context (<c>pa_context_new</c>).</summary>
    /// <param name="api">The mainloop API.</param>
    /// <param name="name">The client name.</param>
    /// <returns>The context.</returns>
    nint ContextNew(nint api, string name);

    /// <summary>Sets the context's state callback (<c>pa_context_set_state_callback</c>).</summary>
    /// <param name="context">The context.</param>
    /// <param name="callback">The unmanaged callback.</param>
    /// <param name="userdata">The callback's userdata.</param>
    void ContextSetStateCallback(nint context, nint callback, nint userdata);

    /// <summary>Connects the context (<c>pa_context_connect</c>).</summary>
    /// <param name="context">The context.</param>
    /// <param name="server">The server, or zero for the default.</param>
    /// <param name="flags">The pa_context_flags.</param>
    /// <param name="api">The spawn API, or zero.</param>
    /// <returns>Negative on failure.</returns>
    int ContextConnect(nint context, nint server, int flags, nint api);

    /// <summary>Gets the context state (<c>pa_context_get_state</c>).</summary>
    /// <param name="context">The context.</param>
    /// <returns>The pa_context_state_t.</returns>
    int ContextGetState(nint context);

    /// <summary>Gets the context's last error (<c>pa_context_errno</c>).</summary>
    /// <param name="context">The context.</param>
    /// <returns>The error.</returns>
    int ContextErrno(nint context);

    /// <summary>Disconnects the context (<c>pa_context_disconnect</c>).</summary>
    /// <param name="context">The context.</param>
    void ContextDisconnect(nint context);

    /// <summary>Releases the context (<c>pa_context_unref</c>).</summary>
    /// <param name="context">The context.</param>
    void ContextUnref(nint context);

    /// <summary>Creates a stream (<c>pa_stream_new</c>) with the default channel map.</summary>
    /// <param name="context">The context.</param>
    /// <param name="name">The stream name.</param>
    /// <param name="spec">The sample specification.</param>
    /// <returns>The stream.</returns>
    nint StreamNew(nint context, string name, in PulseSampleSpec spec);

    /// <summary>Sets the stream's state callback (<c>pa_stream_set_state_callback</c>).</summary>
    /// <param name="stream">The stream.</param>
    /// <param name="callback">The unmanaged callback.</param>
    /// <param name="userdata">The callback's userdata.</param>
    void StreamSetStateCallback(nint stream, nint callback, nint userdata);

    /// <summary>Sets the stream's write callback (<c>pa_stream_set_write_callback</c>).</summary>
    /// <param name="stream">The stream.</param>
    /// <param name="callback">The unmanaged callback.</param>
    /// <param name="userdata">The callback's userdata.</param>
    void StreamSetWriteCallback(nint stream, nint callback, nint userdata);

    /// <summary>Connects a playback stream to the default sink (<c>pa_stream_connect_playback</c>) with the default volume and no sync.</summary>
    /// <param name="stream">The stream.</param>
    /// <param name="attributes">The buffer attributes.</param>
    /// <param name="flags">The pa_stream_flags.</param>
    /// <returns>Negative on failure.</returns>
    int StreamConnectPlayback(nint stream, in PulseBufferAttributes attributes, uint flags);

    /// <summary>Gets the stream state (<c>pa_stream_get_state</c>).</summary>
    /// <param name="stream">The stream.</param>
    /// <returns>The pa_stream_state_t.</returns>
    int StreamGetState(nint stream);

    /// <summary>Gets the server's own buffer to write into (<c>pa_stream_begin_write</c>).</summary>
    /// <param name="stream">The stream.</param>
    /// <param name="data">Receives the buffer.</param>
    /// <param name="bytes">The bytes asked for; receives the bytes granted.</param>
    /// <returns>Negative on failure.</returns>
    int StreamBeginWrite(nint stream, out nint data, ref nuint bytes);

    /// <summary>Writes the buffer from <see cref="StreamBeginWrite"/> at the current position (<c>pa_stream_write</c>, <c>PA_SEEK_RELATIVE</c>).</summary>
    /// <param name="stream">The stream.</param>
    /// <param name="data">The buffer.</param>
    /// <param name="bytes">The bytes written.</param>
    /// <returns>Negative on failure.</returns>
    int StreamWrite(nint stream, nint data, nuint bytes);

    /// <summary>Disconnects the stream (<c>pa_stream_disconnect</c>).</summary>
    /// <param name="stream">The stream.</param>
    /// <returns>Negative on failure.</returns>
    int StreamDisconnect(nint stream);

    /// <summary>Releases the stream (<c>pa_stream_unref</c>).</summary>
    /// <param name="stream">The stream.</param>
    void StreamUnref(nint stream);
}
