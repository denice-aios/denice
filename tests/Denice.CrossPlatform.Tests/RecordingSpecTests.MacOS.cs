// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.Abstractions.Contracts;
using Denice.CrossPlatform.MacOS.Recording;
using Denice.Desktop.Recording;
using Denice.TestHelpers;
using Xunit;
using Xunit.Abstractions;

namespace Denice.CrossPlatform.Tests;

public sealed class RecordingSpecTests : IDisposable
{
    private static readonly float[] ExpectedFirstSamples = [0.1f, 0.2f, 0.3f, 0.4f];

    private readonly ISystemServices _services = SystemServicesBuilder.Real().Build();

    // The recorder's drain polls end at once on a clock that stands still, so its five-second give-up never passes while
    // the encoder works; only the GpuHardware leg below measures real time.
    private readonly InstantWaitClock _clock = InstantWaitClock.Create();
    private readonly string _directory;
    private readonly ITestOutputHelper _output;

    public RecordingSpecTests(ITestOutputHelper output)
    {
        _output = output;
        _directory = _services.FileSystem.GetDirectoryWriter().CreateTempSubdirectory("denice-recording-spec-");
    }

    public void Dispose() => _services.FileSystem.GetDirectoryWriter().DeleteDirectory(_directory, recursive: true);

    [Fact]
    public void ExistingDestinationIsNeverOverwritten()
    {
        string path = Path.Combine(_directory, "existing.mp4");
        _services.FileSystem.GetFileWriter().WriteAllText(path, "existing data");
        Assert.Throws<RecordingException>(() => MacVideoEncoder.Create(path, 64, 64, _ => { }));
        Assert.Equal("existing data", _services.FileSystem.GetFileReader().ReadAllText(path));
    }

    [Fact]
    public void EmptyRecordingCannotReportSuccessfulFinalization()
    {
        RecordingPipeline pipeline = RecordingPipeline.Create();
        _ = pipeline.Start(_clock, () => MacVideoEncoder.Create(Path.Combine(_directory, "empty.mp4"), 64, 64, _ => { }), _ => { });

        pipeline.Finish();

        Assert.Equal(RecordingPipeline.NoVideoFrames, pipeline.RecordingError);
    }

    [Fact]
    public void HeldFrameCatchupIsBoundedAndFinalizesLongGap()
    {
        var pixels = new byte[64 * 64 * 4];
        GCHandle video = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try
        {
            RecordingPipeline pipeline = RecordingPipeline.Create();
            nint bgra = video.AddrOfPinnedObject();
            _ = pipeline.Start(_clock, () => MacVideoEncoder.Create(Path.Combine(_directory, "held-gap.mp4"), 64, 64, buffer => buffer.CopyFrom(bgra, 64 * 4)), _ => { });
            pipeline.RecordFrame(0);
            pipeline.RecordFrame(600);
            Assert.Equal(1, pipeline.AcceptedFrames);
            Assert.InRange(pipeline.EncodedFrames, 1, 9);
            FinishWithDrainTrace(pipeline);
            RecordingAssert.NoError(pipeline.RecordingError);
            Assert.Equal(601, pipeline.EncodedFrames);
            Assert.Equal(1, pipeline.AcceptedFrames);
        }
        finally
        {
            video.Free();
        }
    }

    // GPU: the hardware video encoder (VideoToolbox). Only the osx-arm64 leg runs it until Intel Mac GPU hardware exists.
    [Theory]
    [Trait("Category", "GpuHardware")]
    [InlineData(64, 64, 60, 60, false, 0, 0)]
    [InlineData(1024, 768, 60, 60, false, 0, 0)]
    [InlineData(1024, 768, 240, 162, true, 0, 0)]
    [InlineData(2048, 1450, 240, 230, false, 72, 65)]
    public void NativeEncoderFinalizesVideoAndCapturedPcm(int width, int height, int totalFrames, int audioFrameLimit, bool audioBeforeVideo, int audioStartFrame, int startupSkipFrames)
    {
        string path = Path.Combine(_directory, $"encoder-fixture-{width}x{height}-{totalFrames}-{audioBeforeVideo}.mp4");
        var pixels = new byte[width * height * 4];
        var left = new float[800];
        var right = new float[800];
        GCHandle video = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try
        {
            // The whole recording runs on this test's thread, the recording's thread.
            RecordingPipeline pipeline = RecordingPipeline.Create();
            nint bgra = video.AddrOfPinnedObject();
            FrameClock frames = pipeline.Start(_services.Clock, () => MacVideoEncoder.Create(path, width, height, buffer => buffer.CopyFrom(bgra, width * 4)), _ => { });
            long started = _services.Clock.GetTimestamp();

            // Packet timestamps are milliseconds on the recording clock's base: each packet is produced at its frame's time.
            long originMilliseconds = frames.OriginTimestamp / (_services.Clock.TimestampFrequency / 1000);
            for (int frame = 0; frame < totalFrames; frame++)
            {
                Array.Fill(pixels, (byte)((frame % 64) * 4));
                if (frame >= audioStartFrame)
                {
                    FillTone(left, right, frame);
                }

                // The browser's stream starts with its first packet, as the mixer reports it.
                if (frame == audioStartFrame)
                {
                    pipeline.AudioStarted(2, 48000);
                }

                if (audioBeforeVideo && frame >= audioStartFrame && frame < audioFrameLimit)
                {
                    pipeline.AudioPacket([.. left, .. right], 800, originMilliseconds + (frame * 1000 / 60));
                }

                if (frame == 0 || frame > startupSkipFrames)
                {
                    pipeline.RecordFrame(frame);
                }

                if (!audioBeforeVideo && frame >= audioStartFrame && frame < audioFrameLimit)
                {
                    pipeline.AudioPacket([.. left, .. right], 800, originMilliseconds + (frame * 1000 / 60));
                }

                Pace(TimeSpan.FromSeconds((frame + 1d) / 60) - _services.Clock.GetElapsedTime(started), _services.Clock);
            }

            _output.WriteLine($"Submitted {totalFrames} frames; accepted {pipeline.AcceptedFrames}; encoded {pipeline.EncodedFrames}; dropped {pipeline.DroppedFrames}; elapsed {_services.Clock.GetElapsedTime(started).TotalMilliseconds:F2} ms at {width}x{height}.");
            pipeline.StopIntake();
            FinishWithDrainTrace(pipeline);
            RecordingAssert.NoError(pipeline.RecordingError);
        }
        finally
        {
            video.Free();
        }

        InspectFixture(path);
    }

    [Fact]
    public void AudioBackpressureRetainsPcmAndOverflowPreservesEarlierPackets()
    {
        var queue = AudioPacketQueue.Create(4);
        var first = AudioPacket.Create([0.1f, 0.2f, 0.3f, 0.4f], 2, 0);
        var second = AudioPacket.Create([0.5f, 0.6f, 0.7f, 0.8f], 2, 2);
        queue.Enqueue(first);
        queue.Enqueue(second);
        queue.Drain(_ => false);
        Assert.Equal(2, queue.Count);
        Assert.Throws<IOException>(() => queue.Enqueue(AudioPacket.Create([1f, 1f], 1, 4)));
        var accepted = new List<AudioPacket>();
        queue.Drain(packet =>
        {
            accepted.Add(packet);
            return true;
        });
        Assert.Equal(0, queue.Count);
        Assert.Equal([first, second], accepted);
        Assert.Equal(ExpectedFirstSamples, accepted[0].Samples);
        Assert.Equal(2, accepted[1].Position);
    }

    // Paces the fixture in real time on the recording's thread.
    private static void Pace(TimeSpan wait, TimeProvider clock)
    {
        if (wait > TimeSpan.Zero)
        {
            Task.Delay(wait, clock).GetAwaiter().GetResult();
        }
    }

    private static void FillTone(float[] left, float[] right, int frame)
    {
        for (int sample = 0; sample < left.Length; sample++)
        {
            float value = (float)(0.1 * Math.Sin(2 * Math.PI * 440 * ((frame * 800) + sample) / 48000));
            left[sample] = value;
            right[sample] = value;
        }
    }

    // Writes the held-frame drain's snapshots (S0, every 250 ms, then drained or S1 at the timeout) to the test output,
    // whether the recording finalized or failed.
    private void FinishWithDrainTrace(RecordingPipeline pipeline)
    {
        pipeline.Finish();
        _output.WriteLine(pipeline.LastDrainTrace ?? "No held-frame drain ran.");
        _output.WriteLine(pipeline.RecordingError ?? "The recording finalized.");
    }

    private void InspectFixture(string path)
    {
        byte[] encoded = _services.FileSystem.GetFileReader().ReadAllBytes(path);
        Assert.True(encoded.Length > 1000);
        Assert.Equal("ftyp", System.Text.Encoding.ASCII.GetString(encoded, 4, 4));
        Assert.Contains("avc1", System.Text.Encoding.Latin1.GetString(encoded), StringComparison.Ordinal);
        Assert.Contains("mp4a", System.Text.Encoding.Latin1.GetString(encoded), StringComparison.Ordinal);

        string artifacts = Path.Combine(_services.Environment.GetBaseDirectory(), "TestArtifacts");
        _services.FileSystem.GetDirectoryWriter().CreateDirectory(artifacts);
        _services.FileSystem.GetFileWriter().Copy(path, Path.Combine(artifacts, Path.GetFileName(path)), overwrite: true);
    }
}
