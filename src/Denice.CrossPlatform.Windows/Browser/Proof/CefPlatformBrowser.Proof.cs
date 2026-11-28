// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.CrossPlatform.Windows.Browser;
using Xilium.CefGlue;

namespace Denice.CrossPlatform.Browser;

/// <summary>
/// Windows, compile-selected browser-audio redirection proof only (DeniceAudioRedirectionProof): the approved optional
/// audio hooks patch libcef.dll's audio imports before CEF initializes, hand the mixer's output to the audio sink after
/// each pump and complete it after shutdown. The media-element reference pass instead installs no redirection and hands
/// CEF's own audio capture (Chromium's audio-service output, after the page's media fade) to the audio sink, at 48 kHz
/// stereo so its samples compare one for one with the mixer's. Normal builds do not compile this file.
/// </summary>
internal sealed partial class CefPlatformBrowser
{
    // CEF runs once per process and the audio handler is created by the static platform hook, so the reference pass is
    // selected for the process by its factory; the redirected pass never sets it and gets no audio handler, as before.
    private static bool referenceCapture;

    private MixerCore? proofMixer;
    private TimeProvider? proofClock;
    private IPlatformBrowserAudioSink? proofSink;

    /// <summary>Creates the browser whose audio goes through the given started mixer core.</summary>
    /// <param name="mixer">The mixer core; its output is started before Start and stopped after Shutdown.</param>
    /// <param name="clock">The injected clock.</param>
    /// <returns>The browser capability.</returns>
    internal static IPlatformBrowser CreateWithAudioProof(MixerCore mixer, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(mixer);
        ArgumentNullException.ThrowIfNull(clock);
        return new CefPlatformBrowser { proofMixer = mixer, proofClock = clock };
    }

    /// <summary>
    /// Creates the unredirected reference browser: no audio import is patched, and CEF's own audio capture of the page is
    /// handed to the sink given to Start. CEF mutes the captured page, so this browser must run in its own process, apart
    /// from the redirected pass.
    /// </summary>
    /// <returns>The browser capability.</returns>
    internal static IPlatformBrowser CreateWithAudioReference()
    {
        referenceCapture = true;
        return Create();
    }

    private static ReferenceAudio? CreateReferenceAudioHandler(State owner, IPlatformBrowserAudioSink sink) => referenceCapture ? new ReferenceAudio(owner, sink) : null;

    partial void StartAudio(IPlatformBrowserAudioSink audio)
    {
        if (proofMixer is null || proofClock is null)
        {
            return;
        }

        WindowsAudioRedirection.Install(proofMixer, proofClock);
        proofSink = audio;
    }

    partial void PumpAudio()
    {
        if (proofSink is not null)
        {
            proofMixer!.DrainTo(proofSink);
        }
    }

    partial void FinishAudio()
    {
        if (proofSink is null)
        {
            return;
        }

        proofMixer!.DrainTo(proofSink);
        proofSink.OnAudioStopped();
    }

    /// <summary>CEF's audio capture of the page, 48 kHz stereo planar float, forwarded to the sink.</summary>
    private sealed class ReferenceAudio(State owner, IPlatformBrowserAudioSink sink) : CefAudioHandler
    {
        protected override bool GetAudioParameters(CefBrowser browser, CefAudioParameters parameters)
        {
            // CEF's default is 44.1 kHz; the mixer and the proof's ramps are 48 kHz.
            parameters.ChannelLayout = CefChannelLayout.Stereo;
            parameters.SampleRate = MixerCore.SampleRate;
            return true;
        }

        protected override void OnAudioStreamStarted(CefBrowser browser, in CefAudioParameters parameters, int channels)
        {
            int rate = parameters.SampleRate;
            owner.Invoke(() => sink.OnAudioStarted(channels, rate));
        }

        protected override void OnAudioStreamPacket(CefBrowser browser, nint data, int frames, long pts) => owner.Invoke(() => sink.OnAudioPacket(data, frames, pts));

        protected override void OnAudioStreamStopped(CefBrowser browser) => owner.Invoke(sink.OnAudioStopped);

        protected override void OnAudioStreamError(CefBrowser browser, string message) => owner.Invoke(() => sink.OnAudioError(message));
    }
}
