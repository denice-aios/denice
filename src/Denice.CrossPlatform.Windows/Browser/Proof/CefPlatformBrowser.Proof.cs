// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.CrossPlatform.Windows.Browser;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;
using Xilium.CefGlue;

namespace Denice.CrossPlatform.Browser;

/// <summary>
/// Windows, compile-selected browser-audio redirection proof only (DeniceAudioRedirectionProof): the redirected pass uses
/// the normal browser audio (CefPlatformBrowser.Platform.cs) over the proof's mixer. The media-element reference pass
/// instead installs no redirection and hands CEF's own audio capture (Chromium's audio-service output, after the page's
/// media fade) to the audio sink, at 48 kHz stereo so its samples compare one for one with the mixer's. Normal builds do
/// not compile this file.
/// </summary>
internal sealed partial class CefPlatformBrowser
{
    // CEF runs once per process and the audio handler is created by the static platform hook, so the reference pass is
    // selected for the process by its factory; the redirected pass never sets it and gets no audio handler, as before.
    private static bool referenceCapture;

    // The reference pass installs no redirection and has no mixer.
    private static bool IsUnredirectedReference => referenceCapture;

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

    /// <summary>CEF's audio capture of the page, 48 kHz stereo planar float, forwarded to the sink.</summary>
    private sealed class ReferenceAudio(State owner, IPlatformBrowserAudioSink sink) : CefAudioHandler
    {
        private int _channels;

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
            _channels = channels;
            owner.Invoke(() => sink.OnAudioStarted(channels, rate));
        }

        protected override void OnAudioStreamPacket(CefBrowser browser, nint data, int frames, long pts)
        {
            // CEF's data is one borrowed float pointer per channel, valid only during this call: copy it planar here.
            float[] planar = CefAudioPlanes.Copy(data, _channels, frames);
            owner.Invoke(() => sink.OnAudioPacket(planar, frames, pts));
        }

        protected override void OnAudioStreamStopped(CefBrowser browser) => owner.Invoke(sink.OnAudioStopped);

        protected override void OnAudioStreamError(CefBrowser browser, string message) => owner.Invoke(() => sink.OnAudioError(message));
    }
}
