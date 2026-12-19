// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;

namespace Denice.Desktop.Browser;

/// <summary>Receives a synchronous capture tap of the browser's sole output channel.</summary>
public interface IPlatformBrowserAudioSink
{
    /// <summary>Receives the stream format.</summary>
    /// <param name="channels">The channel count.</param>
    /// <param name="sampleRate">Samples per second.</param>
    void OnAudioStarted(int channels, int sampleRate);

    /// <summary>Copies planar float samples before returning. Timestamp is CEF milliseconds.</summary>
    /// <param name="planarSamples">The borrowed planar float samples, channel by channel: channel c is the <paramref name="frames"/> samples from c × frames.</param>
    /// <param name="frames">The frame consumer or sample count.</param>
    /// <param name="pts">CEF presentation timestamp in milliseconds.</param>
    [AllocationFree]
    void OnAudioPacket(ReadOnlySpan<float> planarSamples, int frames, long pts);

    /// <summary>
    /// Receives the end of the mixer's silence: its cycles up to this timestamp mixed nothing and queued no packet, so the
    /// recording's audio is silence to there. Every packet produced before it has already been delivered.
    /// </summary>
    /// <param name="pts">The end of the silence, in milliseconds on the packets' timestamp base.</param>
    [AllocationFree]
    void OnAudioSilentThrough(long pts);

    /// <summary>Finishes the stream.</summary>
    void OnAudioStopped();

    /// <summary>Reports an audio capture failure.</summary>
    /// <param name="message">The error description.</param>
    void OnAudioError(string message);
}
