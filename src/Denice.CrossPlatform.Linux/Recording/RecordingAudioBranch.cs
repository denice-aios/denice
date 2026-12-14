// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Recording;

namespace Denice.CrossPlatform.Linux.Recording;

/// <summary>
/// The Linux recorder's audio track timeline (production-audio-core): the presentation time and duration of the mixer's
/// 48 kHz blocks on the recording's timeline. The track's GStreamer elements are the native library's (its
/// <c>IGstRecorder</c>).
/// </summary>
internal static class RecordingAudioBranch
{
    private const long NanosecondsPerSecond = 1_000_000_000;

    /// <summary>Gets a sample position's presentation time on the recording's timeline.</summary>
    /// <param name="samplePosition">The sample position at 48 kHz.</param>
    /// <returns>The time in nanoseconds.</returns>
    internal static ulong Nanoseconds(long samplePosition)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(samplePosition);
        return checked((ulong)(Math.BigMul(samplePosition, NanosecondsPerSecond) / IAudioTrackInput.SampleRate));
    }

    /// <summary>Gets the duration of a block, as the difference of its end and start times so consecutive blocks never drift.</summary>
    /// <param name="samplePosition">The block's first sample position.</param>
    /// <param name="frames">The block's sample frames.</param>
    /// <returns>The duration in nanoseconds.</returns>
    internal static ulong Duration(long samplePosition, int frames) => Nanoseconds(samplePosition + frames) - Nanoseconds(samplePosition);
}
