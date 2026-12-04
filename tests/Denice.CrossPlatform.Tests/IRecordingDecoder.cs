// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// Decodes a run's MP4 offline with the OS's own decoder, for the fixtures that check what the recording carries: Linux
/// through ffmpeg, macOS through AVFoundation and Windows through Media Foundation.
/// </summary>
internal interface IRecordingDecoder
{
    /// <summary>Decodes the recording's audio track to its left channel at the recording's rate (48 kHz).</summary>
    /// <param name="recording">The MP4.</param>
    /// <returns>The left channel's samples.</returns>
    float[] DecodeLeftChannel(string recording);

    /// <summary>Decodes the video frame shown at a time of the recording, as its brightness.</summary>
    /// <param name="recording">The MP4.</param>
    /// <param name="seconds">The time, in seconds from the recording's start.</param>
    /// <returns>The frame.</returns>
    LumaFrame DecodeFrame(string recording, double seconds);
}
