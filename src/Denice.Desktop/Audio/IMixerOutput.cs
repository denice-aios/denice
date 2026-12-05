// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Audio;

/// <summary>
/// The browser mixer's own device output, opened through DENICE's own OS audio calls, which the browser redirection
/// never touches. The format is fixed: 48 kHz, two planar float channels. Each OS registers its one output as a shared
/// service in its PlatformServices.Register; the <see cref="BrowserMixer"/> gets it at the point of use. It is
/// restartable: <see cref="Start"/> after <see cref="Stop"/> opens the device again for the next run. Disposing it (the
/// lookup does at shutdown) stops it if it is playing.
/// </summary>
internal interface IMixerOutput : IDisposable
{
    /// <summary>
    /// Opens and starts the device and returns only after its first render cycle; throws if none arrives within three
    /// seconds. Where the OS chooses between outputs (a sound server, or the device), it chooses here.
    /// </summary>
    /// <param name="render">Called on the device's real-time thread for every cycle.</param>
    /// <param name="clock">The injected clock that bounds the start wait.</param>
    void Start(IMixerRender render, TimeProvider clock);

    /// <summary>
    /// Stops the device and releases what <see cref="Start"/> opened, also after a start that threw; called only after CEF
    /// shutdown has returned. Stopping a stopped output does nothing.
    /// </summary>
    void Stop();
}
