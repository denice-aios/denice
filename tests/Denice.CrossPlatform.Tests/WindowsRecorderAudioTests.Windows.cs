// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.Windows.Native.Hardware.Recording;
using Denice.CrossPlatform.Windows.Recording;
using Denice.Desktop.Recording;
using Denice.TestHelpers;
using Microsoft.Extensions.Time.Testing;
using SkiaSharp;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The Windows recorder's AAC track (production-audio-core) through Media Foundation's own encoder, on every Windows test
/// leg with no graphics adapter: an audio-only MP4 is written through the same track creation and sample writes the
/// recorder uses (the hardware assembly's sink writer, without a GPU video input), with the shared audio track over the
/// encoder's audio input, and decoded again. The encoder's audio input needs a started encoder, which needs a GPU, so the
/// track writes through <see cref="AudioOnlyEncoder"/>: the same PCM conversion (<see cref="Pcm16"/>) and sample writes
/// (<see cref="WindowsVideoEncoder.WriteAudioSamples"/>) the encoder's input makes, on an audio-only writer. Each test runs
/// on a real layer (<see cref="TestLookup.BeginReal"/>): Media Foundation writes and reads the MP4 at a path on the real
/// disk, so its folder must be made there, not in the test process's in-memory file system.
/// </summary>
public sealed class WindowsRecorderAudioTests
{
    private const int Rate = IAudioTrackInput.SampleRate;

    [Fact]
    public void TheAacTrackHoldsSilenceThenTheBrowsersPacketsAtTheirTimes()
    {
        using TestLayer t = TestLookup.BeginReal();
        string path = NewRecordingPath();

        using (MfNative.Session session = ServiceLookup.Get<IMfNative>().OpenSession())
        {
            ISinkWriter writers = ServiceLookup.Get<ISinkWriter>();
            Handle writer = writers.CreateForAudio(path);
            try
            {
                int stream = WindowsVideoEncoder.AddAudioStream(writer);
                writers.BeginWriting(writer);
                using var encoder = new AudioOnlyEncoder(writer, stream);
                using TestLayer track = TestLookup.Begin(Unfaked.Production)
                    .Use<IVideoEncoder>(encoder)
                    .Use<TimeProvider>(new FakeTimeProvider());
                WriteSilenceThenTone(writer);
            }
            finally
            {
                writers.Release(writer);
            }
        }

        short[] decoded = WindowsRecordingDecoder.DecodePcm16Stereo(path);

        // AAC adds encoder priming and padding; the decoded length stays within a few frames of 1024 of the written second.
        Assert.InRange(decoded.Length / 2, Rate - 2048, Rate + 4096);
        Assert.True(Rms(decoded, 0.05, 0.4) < 0.01, "The known silence must decode as silence.");
        Assert.True(Rms(decoded, 0.6, 0.95) > 0.25, "The tone must decode at its level after the silence.");
    }

    [Fact]
    public void AnAacTrackThatCannotBeCreatedFailsTheRecordingStartWithItsName()
    {
        using TestLayer t = TestLookup.BeginReal();
        string path = NewRecordingPath();

        using MfNative.Session session = ServiceLookup.Get<IMfNative>().OpenSession();
        ISinkWriter writers = ServiceLookup.Get<ISinkWriter>();
        Handle writer = writers.CreateForAudio(path);
        try
        {
            _ = WindowsVideoEncoder.AddAudioStream(writer);
            writers.BeginWriting(writer);

            // A sink writer that is already writing takes no new stream (MF_E_INVALIDREQUEST).
            RecordingException failure = Assert.Throws<RecordingException>(() => WindowsVideoEncoder.AddAudioStream(writer));
            Assert.StartsWith("Recording could not start: Media Foundation could not create the AAC audio track (48 kHz stereo): ", failure.Message, StringComparison.Ordinal);
            Assert.Throws<ArgumentNullException>(() => WindowsVideoEncoder.AddAudioStream(null!));
        }
        finally
        {
            writers.Release(writer);
        }
    }

    [Fact]
    public void AudioTheEncoderRejectsIsARecordingException()
    {
        using TestLayer t = TestLookup.BeginReal();
        string path = NewRecordingPath();

        using MfNative.Session session = ServiceLookup.Get<IMfNative>().OpenSession();
        ISinkWriter writers = ServiceLookup.Get<ISinkWriter>();
        Handle writer = writers.CreateForAudio(path);
        try
        {
            int stream = WindowsVideoEncoder.AddAudioStream(writer);

            // Samples before BeginWriting are refused by the sink writer.
            RecordingException failure = Assert.Throws<RecordingException>(() => WindowsVideoEncoder.WriteAudioSamples(writer, stream, new short[960], 480, 0));
            Assert.StartsWith("Media Foundation rejected recorded audio: ", failure.Message, StringComparison.Ordinal);
        }
        finally
        {
            writers.Release(writer);
        }
    }

    /// <summary>A new MP4 path in the fixture output folder.</summary>
    private static string NewRecordingPath()
    {
        string directory = Path.Combine(ServiceLookup.Get<IEnvironment>().GetBaseDirectory(), "recorder-audio-fixture");
        ServiceLookup.Get<IDirectoryWriter>().CreateDirectory(directory);
        return Path.Combine(directory, ServiceLookup.Get<IRandomGenerator>().NewGuid().ToString("N") + ".mp4");
    }

    /// <summary>
    /// Through the shared audio track: half a second of known silence, then half a second of a 0.5 full-scale 1 kHz tone in
    /// 10 ms packets; then the file is finalized.
    /// </summary>
    private static void WriteSilenceThenTone(Handle writer)
    {
        AudioTrack track = AudioTrack.Create();
        track.AdvanceSilenceTo(Rate / 2);
        for (int packet = 0; packet < 50; packet++)
        {
            AppendTone(track, Rate / 100, (Rate / 2) + (packet * (Rate / 100)));
        }

        track.Finish();
        Assert.Equal(Rate, track.WrittenPosition);
        ServiceLookup.Get<ISinkWriter>().FinalizeFile(writer);
    }

    private static void AppendTone(AudioTrack track, int frames, long position)
    {
        float[] samples = new float[frames];
        for (int frame = 0; frame < frames; frame++)
        {
            samples[frame] = 0.5f * MathF.Sin(2 * MathF.PI * 1000 * (position + frame) / Rate);
        }

        track.Append([.. samples, .. samples], 2, frames, Rate, new RecordingAudioTimeline.Placement(position, 0));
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

    /// <summary>
    /// The recorder's audio input on an audio-only writer: the encoder's own input converts to PCM 16 and writes at the
    /// timeline position exactly so (<see cref="Pcm16.Convert"/>, <see cref="WindowsVideoEncoder.WriteAudioSamples"/>), and
    /// ends the audio segment; there is no video.
    /// </summary>
    /// <param name="writer">The audio-only writer.</param>
    /// <param name="stream">Its AAC stream.</param>
    private sealed class AudioOnlyEncoder(Handle writer, int stream) : IVideoEncoder, IAudioTrackInput
    {
        private short[] _pcm = [];

        public string Name => "audio-only";

        public IAudioTrackInput Audio => this;

        public bool IsReadyForVideo => false;

        public bool IsReady => true;

        public void Write(float[] interleaved, int frames, long samplePosition)
        {
            int count = Pcm16.Convert(interleaved, frames, ref _pcm);
            WindowsVideoEncoder.WriteAudioSamples(writer, stream, _pcm, count / IAudioTrackInput.Channels, samplePosition);
        }

        public void Complete() => ServiceLookup.Get<ISinkWriter>().EndSegment(writer, stream);

        public void Start(string path, SKSizeI size, int framesPerSecond) => throw new NotSupportedException("The audio-only encoder has no video.");

        public void Close()
        {
            // The test releases the writer.
        }

        public void ThrowIfFailed()
        {
            // Every failure is thrown by the call that met it.
        }

        public void Capture(long frameIndex) => throw new NotSupportedException("The audio-only encoder has no video.");

        public bool IsCaptured(long frameIndex) => throw new NotSupportedException("The audio-only encoder has no video.");

        public void Submit(long frameIndex, int fps) => throw new NotSupportedException("The audio-only encoder has no video.");

        public void EndVideo() => throw new NotSupportedException("The audio-only encoder has no video.");

        public bool FinishWriting() => throw new NotSupportedException("The audio-only encoder has no video.");

        public void Cancel() => throw new NotSupportedException("The audio-only encoder has no video.");

        public void Dispose()
        {
            // The test releases the writer.
        }
    }
}
