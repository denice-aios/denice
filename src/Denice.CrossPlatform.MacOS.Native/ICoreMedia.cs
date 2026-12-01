// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>
/// Core Media: the one owner of the <c>CoreMedia</c> framework in the native owner table. It reads the host clock the
/// browser's audio capture is timed on, converts Core Audio host times to it, and builds the PCM sample buffers the
/// recording's AAC track appends.
/// </summary>
internal interface ICoreMedia
{
    /// <summary>Reads the host clock (<c>CMClockGetHostTimeClock</c>), the mach-absolute-time clock Chromium's audio capture uses.</summary>
    /// <returns>The host time in nanoseconds.</returns>
    long HostNanoseconds();

    /// <summary>Converts a Core Audio host time in system units to nanoseconds on the host clock.</summary>
    /// <param name="hostTime">The host time in system units.</param>
    /// <returns>The nanoseconds.</returns>
    long HostTimeToNanoseconds(ulong hostTime);

    /// <summary>Creates the format description of interleaved 32-bit float linear PCM.</summary>
    /// <param name="sampleRate">The samples per second.</param>
    /// <param name="channels">The interleaved channel count.</param>
    /// <param name="format">The owned format description; invalid when the status is not zero.</param>
    /// <returns>The Core Media status; zero on success.</returns>
    int CreatePcmFormat(int sampleRate, int channels, out RetainedObject format);

    /// <summary>Copies interleaved float PCM into a new ready sample buffer of equally spaced samples.</summary>
    /// <param name="format">The format description from <see cref="CreatePcmFormat"/>.</param>
    /// <param name="interleaved">The interleaved samples; a whole number of frames.</param>
    /// <param name="channels">The interleaved channel count the format was created with.</param>
    /// <param name="samplePosition">The presentation time of the first frame, in samples.</param>
    /// <param name="sampleRate">The samples per second.</param>
    /// <param name="sampleBuffer">The owned sample buffer; invalid when the status is not zero.</param>
    /// <returns>The Core Media status; zero on success.</returns>
    int CreatePcmSampleBuffer(RetainedObject format, ReadOnlySpan<float> interleaved, int channels, long samplePosition, int sampleRate, out RetainedObject sampleBuffer);
}
