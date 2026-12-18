// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using System.Runtime.InteropServices;
using Denice.Composition;
using Denice.CrossPlatform.Windows.Native.Hardware.Recording;
using Denice.CrossPlatform.Windows.Recording;
using Denice.Desktop.Recording;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The Windows fixtures' recording decoder: Media Foundation's source reader (the hardware assembly's
/// <see cref="IMediaReader"/>, from the lookup), audio as interleaved 16-bit PCM and video as NV12, whose first plane is
/// the brightness. The caller's test layer answers the reader and the COM runtime.
/// </summary>
internal sealed class WindowsRecordingDecoder : IRecordingDecoder
{
    /// <summary>The most reads before a track must have ended: far more than any fixture recording's samples.</summary>
    private const int MaxReads = 10_000;

    private const int Rate = IAudioTrackInput.SampleRate;

    /// <summary>Initializes a new instance of the <see cref="WindowsRecordingDecoder"/> class.</summary>
    internal WindowsRecordingDecoder()
    {
    }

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
        using MfNative.Session session = ServiceLookup.Get<IMfNative>().OpenSession();
        IMediaReader readers = ServiceLookup.Get<IMediaReader>();
        MediaReaderState reader = readers.Open(recording);
        try
        {
            Assert.Equal(new DecodedAudioFormat(Rate, 2), readers.DecodeAudioAsPcm16(reader));
            var decoded = new List<short>();
            for (int reads = 0; reads < MaxReads; reads++)
            {
                DecodedSample sample = readers.ReadAudio(reader);
                if (sample.Data is { } bytes)
                {
                    decoded.AddRange(MemoryMarshal.Cast<byte, short>(bytes).ToArray());
                }

                if (sample.EndOfStream)
                {
                    return [.. decoded];
                }
            }
        }
        finally
        {
            readers.Release(reader);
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
        using MfNative.Session session = ServiceLookup.Get<IMfNative>().OpenSession();
        IMediaReader readers = ServiceLookup.Get<IMediaReader>();
        MediaReaderState reader = readers.Open(recording);
        try
        {
            DecodedVideoFormat format = readers.DecodeVideoAsNv12(reader);
            for (int reads = 0; reads < MaxReads; reads++)
            {
                DecodedSample sample = readers.ReadVideo(reader);
                if (sample.Data is not null && !frame(format, sample))
                {
                    return false;
                }

                if (sample.EndOfStream)
                {
                    return true;
                }
            }
        }
        finally
        {
            readers.Release(reader);
        }

        throw new InvalidOperationException("The decoder did not reach the end of the video track.");
    }
}
