// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>
/// The owner side of a browser engine's redirected libpulse calls: the replacement functions, and every call through a
/// function the engine or its real library handed over (the engine's callbacks, the real stream's callback setters, the
/// engine mainloop's time events). A <see cref="IPulseRedirectionTarget"/> reaches native code only through it.
/// </summary>
internal interface IPulseRedirectionHost
{
    /// <summary>Makes <paramref name="target"/> answer the redirected calls, once per process.</summary>
    /// <param name="target">The target.</param>
    /// <returns>The replacement function for each redirected name.</returns>
    /// <exception cref="InvalidOperationException">A target is already installed.</exception>
    IReadOnlyDictionary<string, nint> Redirect(IPulseRedirectionTarget target);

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

    /// <summary>Creates a time event on a mainloop API, due now, whose firings reach <see cref="IPulseRedirectionTarget.TimerFired"/>.</summary>
    /// <param name="api">The mainloop API.</param>
    /// <param name="userdata">The userdata the target receives.</param>
    /// <returns>The time event.</returns>
    nint NewTimer(nint api, nint userdata);

    /// <summary>Frees a time event on its mainloop API.</summary>
    /// <param name="api">The mainloop API.</param>
    /// <param name="timeEvent">The time event.</param>
    void FreeTimer(nint api, nint timeEvent);
}
