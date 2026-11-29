// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.CrossPlatform.Recording;

namespace Denice.CrossPlatform.Linux.Recording;

/// <summary>
/// The Linux recorder's audio track (production-audio-core): a second appsrc taking the mixer's 48 kHz interleaved float
/// stereo, then audioconvert, avenc_aac and aacparse into the recording's existing mp4mux. Every element comes from DENICE's
/// bundled media stack (eng/build-linux-media.sh). An element that cannot be created fails the recording's start, naming
/// the element: there is no video-only fallback.
/// </summary>
internal static class RecordingAudioBranch
{
    /// <summary>The audio appsrc's caps: the mixer's fixed output format.</summary>
    internal const string Caps = "audio/x-raw,format=F32LE,rate=48000,channels=2,layout=interleaved,channel-mask=(bitmask)0x3";

    private const long NanosecondsPerSecond = 1_000_000_000;

    /// <summary>Gets the branch's elements in link order, from the appsrc to the parser that feeds the muxer.</summary>
    internal static IReadOnlyList<GstElementSpec> Elements { get; } =
    [
        new("appsrc", "libgstapp.so", "browser-audio-input"),
        new("audioconvert", "libgstaudioconvert.so", "audio-converter"),
        new("avenc_aac", "libgstlibav.so", "audio-encoder"),
        new("aacparse", "libgstaudioparsers.so", "audio-parser"),
    ];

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

    /// <summary>Gets a sample position's presentation time on the recording's timeline.</summary>
    /// <param name="samplePosition">The sample position at 48 kHz.</param>
    /// <returns>The time in nanoseconds.</returns>
    internal static ulong Nanoseconds(long samplePosition)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(samplePosition);
        return checked((ulong)(Math.BigMul(samplePosition, NanosecondsPerSecond) / RecordingAudioTimeline.SampleRate));
    }

    /// <summary>Gets the duration of a block, as the difference of its end and start times so consecutive blocks never drift.</summary>
    /// <param name="samplePosition">The block's first sample position.</param>
    /// <param name="frames">The block's sample frames.</param>
    /// <returns>The duration in nanoseconds.</returns>
    internal static ulong Duration(long samplePosition, int frames) => Nanoseconds(samplePosition + frames) - Nanoseconds(samplePosition);

    /// <summary>Gets the first audio sample at a video frame's presentation time.</summary>
    /// <param name="videoNanoseconds">The video frame's presentation time in nanoseconds.</param>
    /// <returns>The sample position.</returns>
    internal static long SamplePosition(ulong videoNanoseconds) =>
        checked((long)(videoNanoseconds / NanosecondsPerSecond * RecordingAudioTimeline.SampleRate)
            + RecordingAudioTimeline.FrameSamplePosition((long)(videoNanoseconds % NanosecondsPerSecond), (int)NanosecondsPerSecond));
}
