// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;

namespace Denice.CrossPlatform.Linux.Native.Hardware.Recording;

/// <summary>
/// The shape of the recording's audio track (production-audio-core): a second appsrc taking the mixer's interleaved float
/// stereo, then audioconvert, avenc_aac and aacparse into the recording's existing mp4mux. Every element comes from
/// DENICE's bundled media stack (eng/build-linux-media.sh). An element that cannot be created fails the recording's start,
/// naming the element: there is no video-only fallback.
/// </summary>
internal static class GstAudioBranch
{
    /// <summary>
    /// avenc_aac's start delay in frames: FFmpeg's native AAC encoder puts 1024 frames of priming before the first input
    /// sample (its initial padding). mp4mux does not skip them, so the finished recording's audio edit list does
    /// (<see cref="Mp4AudioPriming"/>).
    /// </summary>
    internal const int EncoderDelayFrames = 1024;

    /// <summary>Gets the branch's elements in link order, from the appsrc to the parser that feeds the muxer.</summary>
    internal static IReadOnlyList<GstElementSpec> Elements { get; } =
    [
        new("appsrc", "libgstapp.so", "browser-audio-input"),
        new("audioconvert", "libgstaudioconvert.so", "audio-converter"),
        new("avenc_aac", "libgstlibav.so", "audio-encoder"),
        new("aacparse", "libgstaudioparsers.so", "audio-parser"),
    ];

    /// <summary>Gets the audio appsrc's caps: the mixer's interleaved float stereo at its rate.</summary>
    /// <param name="sampleRate">The rate, such as 48000.</param>
    /// <param name="channels">The channels; stereo is the one layout described.</param>
    /// <returns>The caps.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The rate is not positive or the channels are not two.</exception>
    internal static string Caps(int sampleRate, int channels)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        ArgumentOutOfRangeException.ThrowIfNotEqual(channels, 2);
        return string.Create(CultureInfo.InvariantCulture, $"audio/x-raw,format=F32LE,rate={sampleRate},channels={channels},layout=interleaved,channel-mask=(bitmask)0x3");
    }

    /// <summary>Describes a recording that cannot start because one audio element is unavailable.</summary>
    /// <param name="element">The element that could not be created or added.</param>
    /// <param name="cause">The GStreamer failure.</param>
    /// <returns>The recording-start failure.</returns>
    internal static InvalidOperationException StartFailure(GstElementSpec element, Exception cause)
    {
        ArgumentNullException.ThrowIfNull(cause);
        return new InvalidOperationException(
            string.Create(CultureInfo.InvariantCulture, $"Recording cannot start: its audio track needs the GStreamer element {element.Factory} from {element.Plugin}, which is unavailable ({cause.Message})."),
            cause);
    }
}
