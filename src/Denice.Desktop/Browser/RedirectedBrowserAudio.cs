// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Audio;

namespace Denice.Desktop.Browser;

/// <summary>
/// The browser's sole audio channel on every OS: every Chromium output stream (and page speech) redirected into the
/// browser mixer, whose mixed output the mixer plays and the browser hands to its audio sink on the main thread. The
/// desktop owns the mixer's lifetime: it starts it before the browser starts and disposes it after CEF shutdown. CEF's own
/// audio capture is not used.
/// </summary>
internal sealed class RedirectedBrowserAudio
{
    private readonly BrowserMixer _mixer;
    private readonly IBrowserAudioRedirection _redirection;
    private IPlatformBrowserAudioSink? _sink;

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
    /// no Chromium stream exists before it.
    /// </summary>
    /// <param name="sink">The browser's audio sink, which receives the mixed audio from here on.</param>
    internal void Install(IPlatformBrowserAudioSink sink)
    {
        ArgumentNullException.ThrowIfNull(sink);
        TimeProvider clock = _mixer.Clock ?? throw new InvalidOperationException("The browser audio mixer must start before the browser.");
        _redirection.Install(_mixer.Core, clock);
        _sink = sink;
    }

    /// <summary>Hands pending mixed audio, and any first failure, to the sink after each message pump.</summary>
    internal void Pump()
    {
        if (_sink is not null)
        {
            _mixer.Core.DrainTo(_sink);
        }
    }

    /// <summary>
    /// Completes the browser audio after CEF shutdown: a redirected stream still open would mean Chromium audio outlived
    /// CEF and is reported, the last mixed audio is handed over, and the sink's stream ends.
    /// </summary>
    internal void Finish()
    {
        if (_sink is null)
        {
            return;
        }

        int open = _redirection.OpenStreams;
        if (open != 0)
        {
            _ = _mixer.Core.Failures.Record(CallbackSites.Redirection, new RedirectionException($"{open} redirected browser audio streams were still open after CEF shutdown."));
        }

        _mixer.Core.DrainTo(_sink);
        _sink.OnAudioStopped();
        _sink = null;
    }
}
