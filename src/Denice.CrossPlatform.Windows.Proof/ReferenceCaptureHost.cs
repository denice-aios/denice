// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.CrossPlatform.Windows.Browser;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;
using Xilium.CefGlue;

namespace Denice.CrossPlatform.Windows.Proof;

/// <summary>
/// The proof's reference capture: a decorator of the Windows CEF host that adds CEF's own audio handler, so the browser's
/// audio reaches the sink unredirected (the reference the redirected path is compared with). Everything else is the
/// Windows host's.
/// </summary>
/// <param name="inner">The Windows host.</param>
internal sealed class ReferenceCaptureHost(IChromiumHost inner) : IChromiumHost
{
    /// <inheritdoc />
    public void ConfigureSettings(CefSettings settings) => inner.ConfigureSettings(settings);

    /// <inheritdoc />
    public void ConfigureCommandLine(CefCommandLine commandLine) => inner.ConfigureCommandLine(commandLine);

    /// <inheritdoc />
    public void ForwardFrame(IPlatformBrowserFrameSink sink, CefPaintElementType type, CefAcceleratedPaintInfo info) => inner.ForwardFrame(sink, type, info);

    /// <inheritdoc />
    public CefAudioHandler? CreateAudioHandler(IPlatformBrowserAudioSink sink) => new ReferenceAudio(sink);

    /// <summary>Creates the Windows browser with CEF's audio handler capturing its audio and no redirection.</summary>
    /// <returns>The browser capability.</returns>
    internal static IPlatformBrowser CreateBrowser() =>
        CefPlatformBrowser.Create(new ReferenceCaptureHost(WindowsChromiumHost.CreateHost()), ServiceLookup.Get<NoPageSpeech>(), null);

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
            float[] planar = new float[_channels * frames];
            ServiceLookup.Get<ICefRuntimeLoader>().CopyAudioPlanes(data, _channels, frames, planar);
            sink.OnAudioPacket(planar, frames, pts);
        }

        protected override void OnAudioStreamStopped(CefBrowser browser) => sink.OnAudioStopped();

        protected override void OnAudioStreamError(CefBrowser browser, string message) => sink.OnAudioError(message);
    }
}
