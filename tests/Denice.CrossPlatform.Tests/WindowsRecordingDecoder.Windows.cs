// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using System.Runtime.InteropServices;
using Denice.CrossPlatform.Windows.Hardware.Recording;
using Denice.CrossPlatform.Windows.Recording;
using Denice.Desktop.Recording;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The Windows fixtures' recording decoder: Media Foundation's source reader (the hardware assembly's
/// <see cref="MediaReader"/>), audio as interleaved 16-bit PCM and video as NV12, whose first plane is the brightness.
/// </summary>
internal sealed class WindowsRecordingDecoder : IRecordingDecoder
{
    /// <summary>The most reads before a track must have ended: far more than any fixture recording's samples.</summary>
    private const int MaxReads = 10_000;

    private const int Rate = RecordingAudioTimeline.SampleRate;

    private WindowsRecordingDecoder()
    {
    }

    /// <summary>Gets the decoder.</summary>
    internal static WindowsRecordingDecoder Shared { get; } = new();

    /// <inheritdoc />
    public float[] DecodeLeftChannel(string recording)
    {
        short[] stereo = DecodePcm16Stereo(recording);
        float[] left = new float[stereo.Length / 2];
        for (int frame = 0; frame < left.Length; frame++)
        {
            left[frame] = stereo[frame * 2] / 32768f;
        }

        return left;
    }

    /// <inheritdoc />
    public LumaFrame DecodeFrame(string recording, double seconds)
    {
        long time = (long)Math.Round(seconds * 10_000_000);
        LumaFrame? found = null;
        _ = ReadVideo(recording, (format, sample) =>
        {
            if (sample.Time < time)
            {
                return true;
            }

            found = new LumaFrame(checked((int)format.Width), checked((int)format.Height), sample.Data!);
            return false;
        });
        return found ?? throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"The recording's video ends before {seconds:F2} s."));
    }

    /// <summary>Decodes the recording's audio track to interleaved 16-bit stereo PCM at the recording's rate.</summary>
    /// <param name="recording">The MP4.</param>
    /// <returns>The interleaved samples.</returns>
    internal static short[] DecodePcm16Stereo(string recording)
    {
        using MfNative.Session session = MfNative.OpenSession();
        using IMediaReader reader = MediaReader.Open(recording);
        Assert.Equal(new DecodedAudioFormat(Rate, 2), reader.DecodeAudioAsPcm16());
        var decoded = new List<short>();
        for (int reads = 0; reads < MaxReads; reads++)
        {
            DecodedSample sample = reader.ReadAudio();
            if (sample.Data is { } bytes)
            {
                decoded.AddRange(MemoryMarshal.Cast<byte, short>(bytes).ToArray());
            }

            if (sample.EndOfStream)
            {
                return [.. decoded];
            }
        }

        throw new InvalidOperationException("The decoder did not reach the end of the audio track.");
    }

    /// <summary>
    /// Decodes the recording's video track to NV12 and hands each decoded frame, in order, with the decoded size, to
    /// <paramref name="frame"/> until it returns <see langword="false"/> or the track ends.
    /// </summary>
    /// <param name="recording">The MP4.</param>
    /// <param name="frame">Takes one decoded frame; returns whether to read on.</param>
    /// <returns><see langword="true"/> when the track ended.</returns>
    internal static bool ReadVideo(string recording, Func<DecodedVideoFormat, DecodedSample, bool> frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        using MfNative.Session session = MfNative.OpenSession();
        using IMediaReader reader = MediaReader.Open(recording);
        DecodedVideoFormat format = reader.DecodeVideoAsNv12();
        for (int reads = 0; reads < MaxReads; reads++)
        {
            DecodedSample sample = reader.ReadVideo();
            if (sample.Data is not null && !frame(format, sample))
            {
                return false;
            }

            if (sample.EndOfStream)
            {
                return true;
            }
        }

        throw new InvalidOperationException("The decoder did not reach the end of the video track.");
    }
}
