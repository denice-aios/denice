// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;

namespace Denice.Desktop.Audio;

/// <summary>
/// The browser mixer on every OS (production-audio-core): the OS-agnostic <see cref="MixerCore"/> played by the OS's
/// registered <see cref="IMixerOutput"/> (MacMixerOutput, WasapiMixerOutput, or Linux's PulseAudio or ALSA output). The
/// desktop starts it before the browser, so the redirection is installed on a running mixer and Chromium's first stream is
/// pulled from its first sample, and stops it only after CEF shutdown, when no Chromium stream can call the mixer. A stopped
/// mixer may start again for the next run.
/// </summary>
internal sealed class BrowserMixer : IDisposable
{
    private bool _started;

    /// <summary>
    /// Initializes a new instance of the <see cref="BrowserMixer"/> class, stopped: the process's one, made in the
    /// assembly's Register method.
    /// </summary>
    internal BrowserMixer()
    {
    }

    /// <summary>Gets a value indicating whether the mixer's output is playing.</summary>
    internal bool IsStarted => _started;

    /// <summary>Stops the mixer's output, when it is playing; call only after CEF shutdown.</summary>
    public void Dispose() => Stop();

    /// <summary>Starts the mixer's output and returns only after its first render cycle; an output that cannot start throws.</summary>
    /// <param name="clock">The injected clock for bounded waits and the redirected streams' timing.</param>
    internal void Start(TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        if (_started)
        {
            throw new InvalidOperationException("The browser audio output has already started.");
        }

        IMixerOutput output = ServiceLookup.Get<IMixerOutput>();
        try
        {
            output.Open(ServiceLookup.Get<MixerCore>(), clock);
        }
        catch
        {
            output.Close();
            throw;
        }

        _started = true;
    }

    /// <summary>Stops the mixer's output; call only after CEF shutdown, when no Chromium stream can reach it.</summary>
    internal void Stop()
    {
        if (!_started)
        {
            return;
        }

        _started = false;
        ServiceLookup.Get<IMixerOutput>().Close();
    }
}
