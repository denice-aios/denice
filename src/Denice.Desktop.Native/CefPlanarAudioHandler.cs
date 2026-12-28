// Copyright (c) Denice.ai. All rights reserved.

using Xilium.CefGlue;

namespace Denice.Desktop.Native;

/// <summary>
/// One browser's CEF audio handler: asks CEF for its target's format and hands each packet to its
/// <see cref="ICefAudioTarget"/> as planar samples, copied by the CEF library's owner
/// (<see cref="CefRuntimeLoader.CopyAudioPlanes"/>) out of the per-channel pointers CEF lends for the call.
/// </summary>
/// <param name="target">What receives the audio.</param>
internal sealed class CefPlanarAudioHandler(ICefAudioTarget target) : CefAudioHandler
{
    private int _channels;

    /// <inheritdoc />
    protected override bool GetAudioParameters(CefBrowser browser, CefAudioParameters parameters)
    {
        if (!target.TryChooseFormat(out CefChannelLayout channelLayout, out int sampleRate))
        {
            return false;
        }

        parameters.ChannelLayout = channelLayout;
        parameters.SampleRate = sampleRate;
        return true;
    }

    /// <inheritdoc />
    protected override void OnAudioStreamStarted(CefBrowser browser, in CefAudioParameters parameters, int channels)
    {
        _channels = channels;
        target.OnStarted(channels, parameters.SampleRate);
    }

    /// <inheritdoc />
    protected override void OnAudioStreamPacket(CefBrowser browser, nint data, int frames, long pts) =>
        target.OnPacket(CefRuntimeLoader.CopyAudioPlanes(data, _channels, frames), frames, pts);

    /// <inheritdoc />
    protected override void OnAudioStreamStopped(CefBrowser browser) => target.OnStopped();

    /// <inheritdoc />
    protected override void OnAudioStreamError(CefBrowser browser, string message) => target.OnError(message);
}
