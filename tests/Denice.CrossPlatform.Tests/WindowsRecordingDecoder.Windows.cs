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

    /// <summary>How much of the recording after a requested time one decoding pass keeps, in 100 ns units: 2.5 s.</summary>
    private const long KeptSeconds = 25_000_000;

    private KeptFrames _kept = KeptFrames.None;
    private string? _keptRecording;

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
    /// <remarks>
    /// Media Foundation's source reader only decodes forward from the start, so each pass keeps the frames of the
    /// <see cref="KeptSeconds"/> from the requested time, and a later frame in them is answered without another pass. The
    /// A/V sync check asks for some 30 frames within about two seconds of the tone (<see cref="AvSync"/>); decoding the
    /// 1080p recording from its start for each one took 50-65 s of the screen fixture's 90 s on the Windows GPU VM.
    /// </remarks>
    public LumaFrame DecodeFrame(string recording, double seconds)
    {
        long time = (long)Math.Round(seconds * 10_000_000);
        if (!string.Equals(recording, _keptRecording, StringComparison.Ordinal) || !_kept.Covers(time))
        {
            _kept = Keep(recording, time);
            _keptRecording = recording;
        }

        return _kept.At(time) ?? throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"The recording's video ends before {seconds:F2} s."));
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

    /// <summary>
    /// Decodes the recording from its start and keeps, as brightness, the last frame before <paramref name="time"/> and the
    /// frames from it to <see cref="KeptSeconds"/> later.
    /// </summary>
    private static KeptFrames Keep(string recording, long time)
    {
        var frames = new List<KeptFrame>();
        bool before = false;
        bool ended = ReadVideo(recording, (format, sample) =>
        {
            int width = checked((int)format.Width);
            int height = checked((int)format.Height);
            if (sample.Time < time)
            {
                // Only the last frame before the time is kept: it shows no frame was skipped up to the kept ones.
                frames.Clear();
                before = true;
            }

            frames.Add(new KeptFrame(sample.Time, new LumaFrame(width, height, sample.Data!.AsSpan(0, width * height).ToArray())));
            return sample.Time <= time + KeptSeconds;
        });
        return new KeptFrames(frames, FromStart: !before, ToEnd: ended);
    }

    /// <summary>One kept frame.</summary>
    /// <param name="Time">Its time, in 100 ns units.</param>
    /// <param name="Frame">Its brightness.</param>
    private sealed record KeptFrame(long Time, LumaFrame Frame);

    /// <summary>The frames one decoding pass kept, in order, with no frame of the recording missing between them.</summary>
    /// <param name="Frames">The kept frames and their times, in 100 ns units.</param>
    /// <param name="FromStart">Whether the first kept frame is the recording's first.</param>
    /// <param name="ToEnd">Whether the last kept frame is the recording's last.</param>
    private sealed record KeptFrames(List<KeptFrame> Frames, bool FromStart, bool ToEnd)
    {
        /// <summary>No frames.</summary>
        internal static readonly KeptFrames None = new([], FromStart: false, ToEnd: false);

        /// <summary>Whether the frame shown at a time is known from these frames: kept, or past the recording's end.</summary>
        internal bool Covers(long time)
        {
            int index = Frames.FindIndex(frame => frame.Time >= time);
            return index < 0 ? ToEnd && Frames.Count > 0 : index > 0 || FromStart;
        }

        /// <summary>The frame shown at a time: the first at or after it; null past the recording's end.</summary>
        internal LumaFrame? At(long time) => Frames.Find(frame => frame.Time >= time)?.Frame;
    }
}
