// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.Desktop.Audio;

namespace Denice.Desktop.Browser;

/// <summary>
/// The browser's sole audio channel on every OS: every Chromium output stream (and page speech) redirected by the OS's
/// registered <see cref="IBrowserAudioRedirection"/> into the browser mixer, whose mixed output the mixer plays and the
/// browser hands to the registered audio sink on the main thread. The desktop owns the mixer's lifetime: it starts it before
/// the browser starts and stops it after CEF shutdown. CEF's own audio capture is not used. Plain state: whether the
/// redirection is installed for the browser's run.
/// </summary>
internal sealed class RedirectedBrowserAudio
{
    private bool _installed;

    /// <summary>
    /// Installs the redirection into the started mixer; called after CefRuntime.Load and before CefRuntime.Initialize, so
    /// no Chromium stream exists before it. From here on the registered audio sink receives the mixed audio.
    /// </summary>
    internal void Install()
    {
        if (!ServiceLookup.Get<BrowserMixer>().IsStarted)
        {
            throw new InvalidOperationException("The browser audio mixer must start before the browser.");
        }

        ServiceLookup.Get<IBrowserAudioRedirection>().Install(ServiceLookup.Get<MixerCore>(), ServiceLookup.Get<TimeProvider>());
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
        int open = ServiceLookup.Get<IBrowserAudioRedirection>().OpenStreams;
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
