// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>
/// DENICE's own PulseAudio client (<c>libpulse</c>), the wall clock libpulse schedules on (libc <c>gettimeofday</c>) and the
/// native environment the audio clients Chromium loads read their server addresses from (libc <c>setenv</c>): the one
/// owner of these in the native owner table. The imports resolve through the runtime's own library loading, not
/// through libcef.so's redirected <c>dlsym</c>, so they always reach the real library. Each call is one libpulse function
/// with the same arguments; callbacks reach managed writers, readers and actions, and samples cross as spans valid only for the call.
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

    /// <summary>Makes each of the context's state changes signal a threaded mainloop (<c>pa_context_set_state_callback</c>).</summary>
    /// <param name="context">The context.</param>
    /// <param name="mainloop">The threaded mainloop to signal.</param>
    void ContextSignalOnStateChange(nint context, nint mainloop);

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

    /// <summary>Makes each of the stream's state changes signal a threaded mainloop (<c>pa_stream_set_state_callback</c>).</summary>
    /// <param name="stream">The stream.</param>
    /// <param name="mainloop">The threaded mainloop to signal.</param>
    void StreamSignalOnStateChange(nint stream, nint mainloop);

    /// <summary>
    /// Delivers the stream's write requests to <paramref name="writer"/> (<c>pa_stream_set_write_callback</c>), until the
    /// stream is released (<see cref="StreamUnref"/>).
    /// </summary>
    /// <param name="stream">The stream.</param>
    /// <param name="writer">The writer.</param>
    void StreamSetWriter(nint stream, IPulseStreamWriter writer);

    /// <summary>
    /// Delivers the stream's read notifications to <paramref name="reader"/> (<c>pa_stream_set_read_callback</c>), until the
    /// stream is released (<see cref="StreamUnref"/>).
    /// </summary>
    /// <param name="stream">The stream.</param>
    /// <param name="reader">The reader.</param>
    void StreamSetReader(nint stream, IPulseStreamReader reader);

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

    /// <summary>
    /// Fills the server's own buffer in place and writes it at the current position: <c>pa_stream_begin_write</c> for some
    /// bytes, <see cref="IPulseStreamWriter.Fill"/> with the granted bytes as interleaved floats, then <c>pa_stream_write</c>
    /// (<c>PA_SEEK_RELATIVE</c>).
    /// </summary>
    /// <param name="stream">The stream.</param>
    /// <param name="bytes">The bytes asked for.</param>
    /// <param name="writer">What fills the buffer.</param>
    /// <returns>The bytes written, or negative when the server gave no buffer or refused the write.</returns>
    int StreamWriteInterleaved(nint stream, int bytes, IPulseStreamWriter writer);

    /// <summary>Connects a record stream to a source (<c>pa_stream_connect_record</c>).</summary>
    /// <param name="stream">The stream.</param>
    /// <param name="device">The source.</param>
    /// <param name="attributes">The buffer attributes.</param>
    /// <param name="flags">The pa_stream_flags.</param>
    /// <returns>Negative on failure.</returns>
    int StreamConnectRecord(nint stream, string device, in PulseBufferAttributes attributes, uint flags);

    /// <summary>
    /// Hands every fragment the record stream holds now to <see cref="IPulseStreamReader.Captured"/> and drops it
    /// (<c>pa_stream_peek</c>, <c>pa_stream_drop</c>).
    /// </summary>
    /// <param name="stream">The stream.</param>
    /// <param name="reader">The reader.</param>
    void StreamDrain(nint stream, IPulseStreamReader reader);

    /// <summary>
    /// Lists the server's modules (<c>pa_context_get_module_info_list</c>); each one reaches <paramref name="listed"/> on the
    /// mainloop's thread, and every callback signals <paramref name="mainloop"/>.
    /// </summary>
    /// <param name="context">The context.</param>
    /// <param name="mainloop">The threaded mainloop to signal.</param>
    /// <param name="listed">Receives each module.</param>
    /// <returns>The operation, or zero when refused.</returns>
    nint ContextListModules(nint context, nint mainloop, Action<PulseModuleInfo> listed);

    /// <summary>Loads a module (<c>pa_context_load_module</c>); its index reaches <paramref name="loaded"/>, then <paramref name="mainloop"/> is signalled.</summary>
    /// <param name="context">The context.</param>
    /// <param name="name">The module.</param>
    /// <param name="argument">Its argument.</param>
    /// <param name="mainloop">The threaded mainloop to signal.</param>
    /// <param name="loaded">Receives the module's index.</param>
    /// <returns>The operation, or zero when refused.</returns>
    nint ContextLoadModule(nint context, string name, string argument, nint mainloop, Action<uint> loaded);

    /// <summary>Unloads a module (<c>pa_context_unload_module</c>), signalling <paramref name="mainloop"/> when done.</summary>
    /// <param name="context">The context.</param>
    /// <param name="index">The module's index.</param>
    /// <param name="mainloop">The threaded mainloop to signal.</param>
    /// <returns>The operation, or zero when refused.</returns>
    nint ContextUnloadModule(nint context, uint index, nint mainloop);

    /// <summary>Gets an operation's state (<c>pa_operation_get_state</c>).</summary>
    /// <param name="operation">The operation.</param>
    /// <returns>The pa_operation_state_t.</returns>
    int OperationGetState(nint operation);

    /// <summary>Releases an operation (<c>pa_operation_unref</c>).</summary>
    /// <param name="operation">The operation.</param>
    void OperationUnref(nint operation);

    /// <summary>Disconnects the stream (<c>pa_stream_disconnect</c>).</summary>
    /// <param name="stream">The stream.</param>
    /// <returns>Negative on failure.</returns>
    int StreamDisconnect(nint stream);

    /// <summary>Releases the stream (<c>pa_stream_unref</c>).</summary>
    /// <param name="stream">The stream.</param>
    void StreamUnref(nint stream);
}
