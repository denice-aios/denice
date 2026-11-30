// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Audio;
using Denice.Desktop.Browser;
using Xilium.CefGlue;

namespace Denice.CrossPlatform.Windows.Browser;

/// <summary>
/// Windows, compile-selected browser-audio redirection proof only (DeniceAudioRedirectionProof): the redirected pass uses
/// the normal browser (<see cref="CreateBrowser(BrowserMixer)"/>) over the proof's mixer. The media-element reference pass instead
/// installs no redirection and hands CEF's own audio capture (Chromium's audio-service output, after the page's media fade)
/// to the audio sink, at 48 kHz stereo so its samples compare one for one with the mixer's. Normal builds do not compile
/// this file; the proof's CEF part moves to a proof IChromiumHost decorator in step 11 of the core layering.
/// </summary>
internal sealed partial class WindowsChromiumHost
{
    private bool _referenceCapture;

    /// <summary>Gets CEF's audio capture for the reference pass, and none for the redirected pass.</summary>
    /// <param name="sink">The browser's contained audio sink.</param>
    /// <returns>The audio handler, or null.</returns>
    public CefAudioHandler? CreateAudioHandler(IPlatformBrowserAudioSink sink) => _referenceCapture ? new ReferenceAudio(sink) : null;

    /// <summary>
    /// Creates the unredirected reference browser: no audio import is patched, and CEF's own audio capture of the page is
    /// handed to the sink given to Start. CEF mutes the captured page, so this browser must run in its own process, apart
    /// from the redirected pass.
    /// </summary>
    /// <returns>The browser capability.</returns>
    internal static IPlatformBrowser CreateBrowserWithAudioReference() =>
        CefPlatformBrowser.Create(new WindowsChromiumHost { _referenceCapture = true }, NoPageSpeech.Instance, null);

    /// <summary>CEF's audio capture of the page, 48 kHz stereo planar float, forwarded to the sink.</summary>
    private sealed class ReferenceAudio(IPlatformBrowserAudioSink sink) : CefAudioHandler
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
            _channels = channels;
            sink.OnAudioStarted(channels, parameters.SampleRate);
        }

        protected override void OnAudioStreamPacket(CefBrowser browser, nint data, int frames, long pts)
        {
            // CEF's data is one borrowed float pointer per channel, valid only during this call: copy it planar here.
            float[] planar = CefAudioPlanes.Copy(data, _channels, frames);
            sink.OnAudioPacket(planar, frames, pts);
        }

        protected override void OnAudioStreamStopped(CefBrowser browser) => sink.OnAudioStopped();

        protected override void OnAudioStreamError(CefBrowser browser, string message) => sink.OnAudioError(message);
    }
}
