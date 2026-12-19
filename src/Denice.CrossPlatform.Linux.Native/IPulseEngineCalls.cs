// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>
/// The calls the PulseAudio redirection makes through functions a browser engine or its real library handed over: the
/// real stream's callback setters, the engine's callbacks and its mainloop's time events. Only the PulseAudio owner
/// (<see cref="PulseAudio"/>) makes them; <see cref="PulseEngineRedirection"/> decides when.
/// </summary>
internal interface IPulseEngineCalls
{
    /// <summary>Clears the real stream's state and write callbacks, so they never fire.</summary>
    /// <param name="stream">The stream.</param>
    /// <param name="setStateCallback">The real <c>pa_stream_set_state_callback</c>.</param>
    /// <param name="setWriteCallback">The real <c>pa_stream_set_write_callback</c>.</param>
    void ClearRealCallbacks(nint stream, nint setStateCallback, nint setWriteCallback);

    /// <summary>Calls an engine's stream notification callback (state).</summary>
    /// <param name="callback">The callback.</param>
    /// <param name="stream">The stream.</param>
    void Notify(PulseCallback callback, nint stream);

    /// <summary>Calls an engine's stream request callback (write) for some bytes.</summary>
    /// <param name="callback">The callback.</param>
    /// <param name="stream">The stream.</param>
    /// <param name="bytes">The bytes asked for.</param>
    void Request(PulseCallback callback, nint stream, int bytes);

    /// <summary>Creates a time event on a mainloop API, due now, whose firings reach <see cref="PulseEngineRedirection.TimerFired"/>.</summary>
    /// <param name="api">The mainloop API.</param>
    /// <param name="userdata">The userdata the firings carry.</param>
    /// <returns>The time event.</returns>
    nint NewTimer(nint api, nint userdata);

    /// <summary>Frees a time event on its mainloop API.</summary>
    /// <param name="api">The mainloop API.</param>
    /// <param name="timeEvent">The time event.</param>
    void FreeTimer(nint api, nint timeEvent);
}
