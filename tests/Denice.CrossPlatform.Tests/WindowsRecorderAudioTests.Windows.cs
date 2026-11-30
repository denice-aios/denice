// Copyright (c) Denice.ai. All rights reserved.

using System.Diagnostics.CodeAnalysis;
using Denice.Abstractions.Contracts;
using Denice.CrossPlatform.Recording;
using Denice.CrossPlatform.Windows.Hardware.Recording;
using Denice.CrossPlatform.Windows.Recording;
using Denice.TestHelpers;
using Vortice.MediaFoundation;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The Windows recorder's AAC track (production-audio-core) through Media Foundation's own encoder, on every Windows test
/// leg with no graphics adapter: an audio-only MP4 is written through the same track creation and sample writes the
/// recorder uses (the hardware assembly's sink writer, without a GPU video input), with the shared audio track over the
/// Windows track input, and decoded again.
/// </summary>
[SuppressMessage("Security", "S6640", Justification = "Recorded audio is handed over as planar float pointers, as the mixer does.")]
public sealed unsafe class WindowsRecorderAudioTests
{
    private const int Rate = RecordingAudioTimeline.SampleRate;

    [Fact]
    public void TheAacTrackHoldsSilenceThenTheBrowsersPacketsAtTheirTimes()
    {
        ISystemServices services = SystemServicesBuilder.Real().Build();
        string directory = Path.Combine(services.Environment.GetBaseDirectory(), "recorder-audio-fixture");
        services.FileSystem.GetDirectoryWriter().CreateDirectory(directory);
        string path = Path.Combine(directory, services.Random.NewGuid().ToString("N") + ".mp4");

        using (MfNative.Session session = MfNative.OpenSession())
        {
            using ISinkWriter writer = SinkWriter.CreateForAudio(path);
            int stream = WindowsVideoRecorder.AddAudioStream(writer);
            writer.BeginWriting();
            var input = WindowsAudioInput.Create((samples, frames, position) => WindowsVideoRecorder.WriteAudioSamples(writer, stream, samples, frames, position), () => writer.EndSegment(stream));
            var track = AudioTrack.Create(input, services.Clock);

            // Half a second of known silence, then half a second of a 0.5 full-scale 1 kHz tone in 10 ms packets.
            track.AdvanceSilenceTo(Rate / 2);
            for (int packet = 0; packet < 50; packet++)
            {
                AppendTone(track, Rate / 100, (Rate / 2) + (packet * (Rate / 100)));
            }

            track.Finish();
            Assert.Equal(Rate, track.WrittenPosition);
            writer.FinalizeFile();
        }

        short[] decoded = Decode(path);

        // AAC adds encoder priming and padding; the decoded length stays within a few frames of 1024 of the written second.
        Assert.InRange(decoded.Length / 2, Rate - 2048, Rate + 4096);
        Assert.True(Rms(decoded, 0.05, 0.4) < 0.01, "The known silence must decode as silence.");
        Assert.True(Rms(decoded, 0.6, 0.95) > 0.25, "The tone must decode at its level after the silence.");
    }

    [Fact]
    public void AnAacTrackThatCannotBeCreatedFailsTheRecordingStartWithItsName()
    {
        ISystemServices services = SystemServicesBuilder.Real().Build();
        string directory = Path.Combine(services.Environment.GetBaseDirectory(), "recorder-audio-fixture");
        services.FileSystem.GetDirectoryWriter().CreateDirectory(directory);
        string path = Path.Combine(directory, services.Random.NewGuid().ToString("N") + ".mp4");

        using MfNative.Session session = MfNative.OpenSession();
        using ISinkWriter writer = SinkWriter.CreateForAudio(path);
        _ = WindowsVideoRecorder.AddAudioStream(writer);
        writer.BeginWriting();

        // A sink writer that is already writing takes no new stream (MF_E_INVALIDREQUEST).
        IOException failure = Assert.Throws<IOException>(() => WindowsVideoRecorder.AddAudioStream(writer));
        Assert.StartsWith("Recording could not start: Media Foundation could not create the AAC audio track (48 kHz stereo): ", failure.Message, StringComparison.Ordinal);
        Assert.Throws<ArgumentNullException>(() => WindowsVideoRecorder.AddAudioStream(null!));
    }

    [Fact]
    public void AudioTheEncoderRejectsIsAnIOException()
    {
        ISystemServices services = SystemServicesBuilder.Real().Build();
        string directory = Path.Combine(services.Environment.GetBaseDirectory(), "recorder-audio-fixture");
        services.FileSystem.GetDirectoryWriter().CreateDirectory(directory);
        string path = Path.Combine(directory, services.Random.NewGuid().ToString("N") + ".mp4");

        using MfNative.Session session = MfNative.OpenSession();
        using ISinkWriter writer = SinkWriter.CreateForAudio(path);
        int stream = WindowsVideoRecorder.AddAudioStream(writer);

        // Samples before BeginWriting are refused by the sink writer.
        IOException failure = Assert.Throws<IOException>(() => WindowsVideoRecorder.WriteAudioSamples(writer, stream, new short[960], 480, 0));
        Assert.StartsWith("Media Foundation rejected recorded audio: ", failure.Message, StringComparison.Ordinal);
    }

    private static void AppendTone(AudioTrack track, int frames, long position)
    {
        float[] samples = new float[frames];
        for (int frame = 0; frame < frames; frame++)
        {
            samples[frame] = 0.5f * MathF.Sin(2 * MathF.PI * 1000 * (position + frame) / Rate);
        }

        fixed (float* data = samples)
        {
            nint* planes = stackalloc nint[2] { (nint)data, (nint)data };
            track.Append((nint)planes, 2, frames, Rate, position);
        }
    }

    [SuppressMessage("Denice.Architecture", "DN0104", Justification = "This fixture decodes its own audio-only artifact with Media Foundation's source reader; no product decoder interface exists.")]
    private static short[] Decode(string path)
    {
        using MfNative.Session session = MfNative.OpenSession();
        using IMFSourceReader reader = MediaFactory.MFCreateSourceReaderFromURL(path, null!);
        using IMFMediaType type = MediaFactory.MFCreateMediaType();
        type.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Audio).CheckError();
        type.Set(MediaTypeAttributeKeys.Subtype, AudioFormatGuids.Pcm).CheckError();
        type.Set(MediaTypeAttributeKeys.AudioBitsPerSample, 16u).CheckError();
        reader.SetCurrentMediaType(SourceReaderIndex.FirstAudioStream, type);
        using IMFMediaType actual = reader.GetCurrentMediaType(SourceReaderIndex.FirstAudioStream);
        Assert.Equal((uint)Rate, actual.GetUInt32(MediaTypeAttributeKeys.AudioSamplesPerSecond));
        Assert.Equal(2u, actual.GetUInt32(MediaTypeAttributeKeys.AudioNumChannels));
        var decoded = new List<short>();
        for (int reads = 0; reads < 1000; reads++)
        {
            using IMFSample? sample = reader.ReadSample(SourceReaderIndex.FirstAudioStream, SourceReaderControlFlag.None, out _, out SourceReaderFlag flags, out _);
            if (sample is not null)
            {
                using IMFMediaBuffer buffer = sample.ConvertToContiguousBuffer();
                buffer.Lock(out nint data, out _, out int length);
                try
                {
                    decoded.AddRange(new ReadOnlySpan<short>((void*)data, length / 2).ToArray());
                }
                finally
                {
                    buffer.Unlock();
                }
            }

            if (flags.HasFlag(SourceReaderFlag.EndOfStream))
            {
                return [.. decoded];
            }
        }

        throw new InvalidOperationException("The decoder did not reach the end of the audio track.");
    }

    private static double Rms(short[] stereo, double fromSeconds, double toSeconds)
    {
        int first = (int)(fromSeconds * Rate) * 2;
        int last = Math.Min(stereo.Length, (int)(toSeconds * Rate) * 2);
        double sum = 0;
        for (int index = first; index < last; index++)
        {
            double sample = stereo[index] / 32768.0;
            sum += sample * sample;
        }

        return Math.Sqrt(sum / Math.Max(1, last - first));
    }
}
