// Copyright (c) Denice.ai. All rights reserved.

using Xilium.CefGlue;

namespace Denice.Desktop.Native;

/// <summary>
/// What receives one browser's audio, through the audio handler <see cref="ICefRuntimeLoader"/> makes. Each packet arrives
/// as planar samples (channel after channel), copied out of the memory CEF lends for the call.
/// </summary>
public interface ICefAudioTarget
{
    /// <summary>Gets the stream format to ask CEF for.</summary>
    /// <param name="channelLayout">The channel layout.</param>
    /// <param name="sampleRate">The sample rate.</param>
    /// <returns><see langword="true"/> to capture the audio; <see langword="false"/> to leave it to CEF.</returns>
    bool TryChooseFormat(out CefChannelLayout channelLayout, out int sampleRate);

    /// <summary>Called when a stream starts.</summary>
    /// <param name="channels">The stream's channels.</param>
    /// <param name="sampleRate">The stream's sample rate.</param>
    void OnStarted(int channels, int sampleRate);

    /// <summary>Called with one packet of the stream.</summary>
    /// <param name="planar">The packet's samples, channel after channel, <paramref name="frames"/> each.</param>
    /// <param name="frames">The frames per channel.</param>
    /// <param name="pts">The packet's presentation time, in milliseconds.</param>
    void OnPacket(ReadOnlySpan<float> planar, int frames, long pts);

    /// <summary>Called when the stream stops.</summary>
    void OnStopped();

    /// <summary>Called when the stream fails.</summary>
    /// <param name="message">CEF's message.</param>
    void OnError(string message);
}
