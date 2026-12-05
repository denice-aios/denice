// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.Desktop.Audio;

namespace Denice.Desktop.Browser;

/// <summary>
/// The browser's sole audio channel on every OS: every Chromium output stream (and page speech) redirected into the
/// browser mixer, whose mixed output the mixer plays and the browser hands to the registered audio sink on the main thread.
/// The desktop owns the mixer's lifetime: it starts it before the browser starts and disposes it after CEF shutdown. CEF's
/// own audio capture is not used.
/// </summary>
internal sealed class RedirectedBrowserAudio
{
    private readonly BrowserMixer _mixer;
    private readonly IBrowserAudioRedirection _redirection;
    private bool _installed;

    private RedirectedBrowserAudio(BrowserMixer mixer, IBrowserAudioRedirection redirection)
    {
        _mixer = mixer;
        _redirection = redirection;
    }

    /// <summary>Creates the browser audio over a stopped or started mixer and the OS's redirection.</summary>
    /// <param name="mixer">The browser mixer, which must have started by the time the browser starts.</param>
    /// <param name="redirection">The OS's redirection of Chromium's output streams.</param>
    /// <returns>The browser audio.</returns>
    internal static RedirectedBrowserAudio Create(BrowserMixer mixer, IBrowserAudioRedirection redirection)
    {
        ArgumentNullException.ThrowIfNull(mixer);
        ArgumentNullException.ThrowIfNull(redirection);
        return new RedirectedBrowserAudio(mixer, redirection);
    }

    /// <summary>
    /// Installs the redirection into the started mixer; called after CefRuntime.Load and before CefRuntime.Initialize, so
    /// no Chromium stream exists before it. From here on the registered audio sink receives the mixed audio.
    /// </summary>
    internal void Install()
    {
        if (!_mixer.IsStarted)
        {
            throw new InvalidOperationException("The browser audio mixer must start before the browser.");
        }

        _redirection.Install(ServiceLookup.Get<MixerCore>(), ServiceLookup.Get<TimeProvider>());
        _installed = true;
    }

    /// <summary>Hands pending mixed audio, and any first failure, to the sink after each message pump.</summary>
    internal void Pump()
    {
        if (_installed)
        {
            ServiceLookup.Get<MixerCore>().DrainTo(ServiceLookup.Get<IPlatformBrowserAudioSink>());
        }
    }

    /// <summary>
    /// Completes the browser audio after CEF shutdown: a redirected stream still open would mean Chromium audio outlived
    /// CEF and is reported, the last mixed audio is handed over, and the sink's stream ends.
    /// </summary>
    internal void Finish()
    {
        if (!_installed)
        {
            return;
        }

        MixerCore core = ServiceLookup.Get<MixerCore>();
        int open = _redirection.OpenStreams;
        if (open != 0)
        {
            _ = core.Failures.Record(CallbackSites.Redirection, new RedirectionException($"{open} redirected browser audio streams were still open after CEF shutdown."));
        }

        IPlatformBrowserAudioSink sink = ServiceLookup.Get<IPlatformBrowserAudioSink>();
        core.DrainTo(sink);
        sink.OnAudioStopped();
        _installed = false;
    }
}
