// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using System.Runtime.InteropServices;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.MacOS.Desktop;
using Denice.CrossPlatform.MacOS.Hardware.Desktop;
using Denice.CrossPlatform.MacOS.Hardware.Recording;
using Denice.CrossPlatform.MacOS.Recording;
using Denice.Desktop.Frames;
using Denice.Desktop.Recording;
using Denice.TestHelpers;
using SkiaSharp;
using Xunit;
using Xunit.Abstractions;

namespace Denice.CrossPlatform.Tests;

public sealed class RecordingSpecTests : IDisposable
{
    private static readonly float[] ExpectedFirstSamples = [0.1f, 0.2f, 0.3f, 0.4f];

    // The recorder's waits (the audio track's drain at finish) end at once on a clock that stands still, so its five-second
    // give-up never passes while the encoder works; only the GpuHardware legs below measure real time.
    private readonly InstantWaitClock _clock = InstantWaitClock.Create();
    private readonly FakeMetalWindow _gpu = new();
    private readonly FakeCocoaEventLoop _cocoa = new();
    private readonly ITestOutputHelper _output;
    private string _directory = string.Empty;

    public RecordingSpecTests(ITestOutputHelper output) => _output = output;

    public void Dispose()
    {
        _gpu.Dispose();
        if (_directory.Length == 0)
        {
            return;
        }

        using TestLayer cleanup = TestLookup.Begin(Unfaked.Production);
        ServiceLookup.Get<IDirectoryWriter>().DeleteDirectory(_directory, recursive: true);
    }

    [Fact]
    public void ExistingDestinationIsNeverOverwritten()
    {
        using TestLayer layer = Begin(_clock);
        string path = Path.Combine(_directory, "existing.mp4");
        ServiceLookup.Get<IFileWriter>().WriteAllText(path, "existing data");
        using var encoder = new MacVideoEncoder();
        Assert.Throws<RecordingException>(() => encoder.Start(path, new SKSizeI(64, 64)));
        Assert.Equal("existing data", ServiceLookup.Get<IFileReader>().ReadAllText(path));
    }

    [Fact]
    public void EmptyRecordingCannotReportSuccessfulFinalization()
    {
        using TestLayer layer = Begin(_clock);
        using MacGpuWindow window = Window(layer);
        RecordingPipeline pipeline = RecordingPipeline.Create();
        using var encoder = new MacVideoEncoder();
        _ = pipeline.Start(Encoder(layer, encoder, Path.Combine(_directory, "empty.mp4")), _ => { });

        pipeline.Finish();

        Assert.Equal(RecordingPipeline.NoVideoFrames, pipeline.RecordingError);
    }

    [Fact]
    public void ALongGapFinalizesWithACopyJustUnderEachFragment()
    {
        using TestLayer layer = Begin(_clock);
        using MacGpuWindow window = Window(layer);
        using CapturedPixels video = CapturedPixels.Fill(layer, 64, 64);
        RecordingPipeline pipeline = RecordingPipeline.Create();
        using var encoder = new MacVideoEncoder();
        string path = Path.Combine(_directory, "long-gap.mp4");
        FrameClock frames = pipeline.Start(Encoder(layer, encoder, path), _ => { });
        pipeline.MixerStarted();
        pipeline.RecordFrame(0);

        // The mixer reports ten silent seconds; the track takes them only as the frame on screen is copied ahead of them.
        pipeline.AudioSilentThrough((frames.OriginTimestamp / (_clock.TimestampFrequency / 1000)) + 10000);
        long started = _clock.GetTimestamp();
        while (!pipeline.IsReadyForFrame() | pipeline.HeldCopies < 10)
        {
            Assert.True(_clock.GetElapsedTime(started) < TimeSpan.FromSeconds(10), $"The silence reached {pipeline.HeldCopies} copies within ten seconds.");
        }

        pipeline.RecordFrame(600);
        Assert.Equal(2, pipeline.AcceptedFrames);
        Assert.Equal(10, pipeline.HeldCopies);
        FinishAndReport(pipeline);
        RecordingAssert.NoError(pipeline.RecordingError);
        Assert.Equal(2, pipeline.AcceptedFrames);
        AssertNoFrameOutlastsAFragment(path);
    }

    // GPU: the hardware video encoder (VideoToolbox). Only the osx-arm64 leg runs it until Intel Mac GPU hardware exists.
    [Theory]
    [Trait("Category", "GpuHardware")]
    [InlineData(64, 64, 60, 60, false, 0, 0)]
    [InlineData(1024, 768, 60, 60, false, 0, 0)]
    [InlineData(1024, 768, 240, 162, true, 0, 0)]
    [InlineData(2048, 1450, 240, 230, false, 72, 65)]

    // A pause just over a second (frame 0 on screen for 62 slots, 1.033 s) and one of five seconds, each followed by frames:
    // CI run 47570994146 failed AVAssetWriter's append after a 1.1 s frame. Each is now copied before a fragment ends.
    [InlineData(1024, 768, 180, 180, false, 0, 61)]
    [InlineData(1024, 768, 420, 420, false, 0, 300)]
    public void NativeEncoderFinalizesVideoAndCapturedPcm(int width, int height, int totalFrames, int audioFrameLimit, bool audioBeforeVideo, int audioStartFrame, int startupSkipFrames)
    {
        // Real time: the hardware encoder is paced and measured on the real clock. PROBE ONLY: run alone (the probe's filter),
        // nothing has started the service lookup yet, so a production layer comes first.
        using TestLayer production = TestLookup.Begin(Unfaked.Production);
        TimeProvider clock = ServiceLookup.Get<TimeProvider>();
        using TestLayer layer = Begin(clock);
        string path = Path.Combine(_directory, $"encoder-fixture-{width}x{height}-{totalFrames}-{audioBeforeVideo}.mp4");
        var left = new float[800];
        var right = new float[800];
        using MacGpuWindow window = Window(layer, new WindowGeometry(width, height, 1));
        using CapturedPixels video = CapturedPixels.Fill(layer, width, height);

        // The whole recording runs on this test's thread, the recording's thread.
        RecordingPipeline pipeline = RecordingPipeline.Create();
        using var encoder = new MacVideoEncoder();
        FrameClock frames = pipeline.Start(Encoder(layer, encoder, path), _ => { });
        long started = clock.GetTimestamp();

        // Packet timestamps are milliseconds on the recording clock's base: each packet is produced at its frame's time.
        long originMilliseconds = frames.OriginTimestamp / (clock.TimestampFrequency / 1000);
        for (int frame = 0; frame < totalFrames; frame++)
        {
            Array.Fill(video.Pixels, (byte)((frame % 64) * 4));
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

            Pace(TimeSpan.FromSeconds((frame + 1d) / 60) - clock.GetElapsedTime(started), clock);
        }

        _output.WriteLine($"Submitted {totalFrames} frames; accepted {pipeline.AcceptedFrames}; held copies {pipeline.HeldCopies}; dropped {pipeline.DroppedFrames}; elapsed {clock.GetElapsedTime(started).TotalMilliseconds:F2} ms at {width}x{height}.");
        pipeline.StopIntake();
        FinishAndReport(pipeline);
        RecordingAssert.NoError(pipeline.RecordingError);

        InspectFixture(path);
        AssertNoFrameOutlastsAFragment(path);
    }

    // GPU: VideoToolbox's hardware H.264 encoder through AVAssetWriter, fed only captured frames at uneven slots
    // (UnevenFrameTimesProof).
    [Fact]
    [Trait("Category", "GpuHardware")]
    public void NativeEncoderKeepsUnevenFrameTimes()
    {
        TimeProvider clock = ServiceLookup.Get<TimeProvider>();
        using TestLayer layer = Begin(clock);
        string path = Path.Combine(_directory, "uneven-frame-times.mp4");
        using MacGpuWindow window = Window(layer, new WindowGeometry(256, 256, 1));
        using CapturedPixels video = CapturedPixels.Fill(layer, 256, 256);
        using var encoder = new MacVideoEncoder();
        IVideoEncoder started = Encoder(layer, encoder, path)();

        UnevenFrameTimesProof.Record(started, frame => Array.Fill(video.Pixels, (byte)(frame * 16)), () => { }, clock);

        UnevenFrameTimesProof.AssertTimes(path, _output);
        InspectFixture(path);
    }

    // PROBE ONLY (branch repro/mac-fragment-probe, no PR): which pause, copy and fragment settings AVAssetWriter accepts at
    // the recording's real sizes. Frame 0, then a pause of `pause` slots with no new frame, then a frame every slot; silent
    // audio is written in real time, as the mixer's silence is, but never past the next copy's slot while copies are on
    // (`copyEvery` > 0, re-appending the last pixel buffer). `fragmentSeconds` 0 leaves movie fragments off.
    [Theory]
    [Trait("Category", "GpuHardware")]
    [InlineData(1920, 1080, 0, 0, 0)]
    [InlineData(1920, 1080, 61, 0, 0)]
    [InlineData(1920, 1080, 300, 0, 0)]
    [InlineData(1920, 1080, 600, 0, 0)]
    [InlineData(1920, 1080, 0, 15, 1)]
    [InlineData(1920, 1080, 61, 15, 1)]
    [InlineData(1920, 1080, 300, 15, 1)]
    [InlineData(1920, 1080, 600, 15, 1)]
    [InlineData(2048, 1450, 0, 0, 0)]
    [InlineData(2048, 1450, 61, 0, 0)]
    [InlineData(2048, 1450, 300, 0, 0)]
    [InlineData(2048, 1450, 600, 0, 0)]
    [InlineData(2048, 1450, 0, 15, 1)]
    [InlineData(2048, 1450, 61, 15, 1)]
    [InlineData(2048, 1450, 300, 15, 1)]
    [InlineData(2048, 1450, 600, 15, 1)]
    public async Task FragmentProbe(int width, int height, int pause, int copyEvery, int fragmentSeconds)
    {
        // Real time: AVAssetWriter is paced and measured on the real clock. Run alone (the probe's filter), nothing has
        // started the service lookup yet, so a production layer comes first.
        using TestLayer production = TestLookup.Begin(Unfaked.Production);
        TimeProvider clock = ServiceLookup.Get<TimeProvider>();
        using TestLayer layer = Begin(clock);
        string arm = string.Create(CultureInfo.InvariantCulture, $"{width}x{height} pause={pause} copyEvery={copyEvery} fragments={fragmentSeconds}");
        string path = Path.Combine(_directory, $"probe-{width}-{pause}-{copyEvery}-{fragmentSeconds}.mp4");
        using MacGpuWindow window = Window(layer, new WindowGeometry(width, height, 1));
        using CapturedPixels video = CapturedPixels.Fill(layer, width, height);
        using var encoder = new MacVideoEncoder { ProbeFragmentSeconds = fragmentSeconds };
        var run = new ProbeRun(encoder, clock, copyEvery, video.Pixels);
        string outcome;
        try
        {
            _ = Encoder(layer, encoder, path)();
            run.Record(pause, pause + 120);
            Task<bool> finishing = Task.Factory.StartNew(encoder.FinishWriting, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            outcome = await finishing.WaitAsync(TimeSpan.FromSeconds(30), clock) ? "finalized" : "FINALIZE FAILED";
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException)
        {
            outcome = "FAILED: " + exception.Message.ReplaceLineEndings(" ") + "; " + encoder.ProbeWriterState.ReplaceLineEndings(" ");
        }
        finally
        {
            encoder.Close();
        }

        if (string.Equals(outcome, "finalized", StringComparison.Ordinal))
        {
            byte[] file = ServiceLookup.Get<IFileReader>().ReadAllBytes(path);
            Mp4VideoTiming timing = Mp4VideoTiming.Read(file);
            outcome += string.Create(CultureInfo.InvariantCulture, $" | {file.Length} bytes | {timing.DurationSeconds.Count} video samples | longest {timing.DurationSeconds.Max():F3} s");
        }

        _output.WriteLine($"PROBE RESULT {arm}: {outcome}");
        foreach (string line in run.Lines)
        {
            _output.WriteLine($"PROBE {arm}: {line}");
        }
    }

    // PROBE ONLY: records 30 s at 1920x1080 to DENICE_PROBE_KILL_PATH with the process's fragment setting
    // (DENICE_PROBE_FRAGMENT_SECONDS), writing <path>.started after the encoder starts, so the workflow can SIGKILL the
    // process mid-recording. Without the variable it records nothing.
    [Fact]
    [Trait("Category", "GpuHardware")]
    public void KillProbeRecords()
    {
        using TestLayer production = TestLookup.Begin(Unfaked.Production);
        if (ServiceLookup.Get<IEnvironment>().GetEnvironmentVariable("DENICE_PROBE_KILL_PATH") is not { Length: > 0 } path)
        {
            return;
        }

        TimeProvider clock = ServiceLookup.Get<TimeProvider>();
        using TestLayer layer = Begin(clock);
        using MacGpuWindow window = Window(layer, new WindowGeometry(1920, 1080, 1));
        using CapturedPixels video = CapturedPixels.Fill(layer, 1920, 1080);
        using var encoder = new MacVideoEncoder();
        _ = Encoder(layer, encoder, path)();
        ServiceLookup.Get<IFileWriter>().WriteAllText(path + ".started", "started");
        new ProbeRun(encoder, clock, 0, video.Pixels) { ProgressPath = path + ".progress" }.Record(0, 1800);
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

    /// <summary>Registers the real encoder on the layer and returns the start the pipeline calls, which records to the path at the window's size.</summary>
    private static Func<IVideoEncoder> Encoder(TestLayer layer, MacVideoEncoder encoder, string path)
    {
        _ = layer.Use<IVideoEncoder>(encoder);
        return () =>
        {
            encoder.Start(path, ServiceLookup.Get<IDesktopWindow>().PixelSize);
            return encoder;
        };
    }

    private static void InspectFixture(string path)
    {
        byte[] encoded = ServiceLookup.Get<IFileReader>().ReadAllBytes(path);
        Assert.True(encoded.Length > 1000);
        Assert.Equal("ftyp", System.Text.Encoding.ASCII.GetString(encoded, 4, 4));
        Assert.Contains("avc1", System.Text.Encoding.Latin1.GetString(encoded), StringComparison.Ordinal);
        Assert.Contains("mp4a", System.Text.Encoding.Latin1.GetString(encoded), StringComparison.Ordinal);

        string artifacts = Path.Combine(ServiceLookup.Get<IEnvironment>().GetBaseDirectory(), "TestArtifacts");
        ServiceLookup.Get<IDirectoryWriter>().CreateDirectory(artifacts);
        ServiceLookup.Get<IFileWriter>().Copy(path, Path.Combine(artifacts, Path.GetFileName(path)), overwrite: true);
    }

    // Every sample but the last lasts at most RecordingPipeline.LongestFrameSlots, one slot under a movie fragment.
    private void AssertNoFrameOutlastsAFragment(string path)
    {
        Mp4VideoTiming timing = Mp4VideoTiming.Read(ServiceLookup.Get<IFileReader>().ReadAllBytes(path));
        double longest = timing.DurationSeconds.SkipLast(1).DefaultIfEmpty(0).Max();
        double limit = (double)RecordingPipeline.LongestFrameSlots(FrameClock.DefaultFramesPerSecond) / FrameClock.DefaultFramesPerSecond;
        _output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Longest video sample {longest:F3} s; limit {limit:F3} s."));

        // PROBE ONLY: with no copies (option A), the cap is not a rule; the longest sample is only reported.
        if (!string.Equals(ServiceLookup.Get<IEnvironment>().GetEnvironmentVariable("DENICE_PROBE_NO_COPIES"), "1", StringComparison.Ordinal))
        {
            Assert.True(longest <= limit + 0.001, string.Create(CultureInfo.InvariantCulture, $"A video sample lasts {longest:F3} s, longer than {limit:F3} s."));
        }
    }

    // Writes whether the recording finalized or failed to the test output.
    private void FinishAndReport(RecordingPipeline pipeline)
    {
        pipeline.Finish();
        _output.WriteLine(pipeline.RecordingError ?? "The recording finalized.");
    }

    /// <summary>
    /// Begins the test's layer over production, which gives the real writer, pool buffers, Core Media and AAC input, with
    /// the given clock, and makes the test's fresh temporary directory.
    /// </summary>
    private TestLayer Begin(TimeProvider clock)
    {
        TestLayer layer = TestLookup.Begin(Unfaked.Production).Use(clock);
        _directory = ServiceLookup.Get<IDirectoryWriter>().CreateTempSubdirectory("denice-recording-spec-");
        return layer;
    }

    /// <summary>
    /// Opens the desktop window the encoder captures, over the GPU window with no GPU, registered on the layer, with one
    /// presented frame.
    /// </summary>
    private MacGpuWindow Window(TestLayer layer, WindowGeometry? geometry = null)
    {
        _gpu.CurrentGeometry = geometry ?? new WindowGeometry(64, 64, 1);
        MacGpuWindow window = _gpu.OpenWindow(layer, _cocoa);
        _ = layer.Use<IDesktopWindow>(window);
        using OrbScene scene = OrbScene.Create((width, height) => SKSurface.Create(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul)));
        SKSizeI size = window.PixelSize;
        window.Present(0, new SceneLayout(scene, window.PointSize, SKRect.Create(size.Width, size.Height), size, null, null, null, default, OrbPose.AtRest(OrbLook.Idle)));
        return window;
    }

    /// <summary>PROBE ONLY: one probe arm's recording, frame by frame in real time, with a line per append.</summary>
    private sealed class ProbeRun(MacVideoEncoder encoder, TimeProvider clock, int copyEvery, byte[] pixels)
    {
        private const int Fps = 60;
        private readonly AudioTrack _audio = AudioTrack.Create();
        private readonly long _started = clock.GetTimestamp();
        private long _lastVideo = -1;

        internal List<string> Lines { get; } = [];

        /// <summary>Gets the file that gets every thirtieth append's line, if any (the kill probe's progress).</summary>
        internal string? ProgressPath { get; init; }

        private TimeSpan Elapsed => clock.GetElapsedTime(_started);

        internal void Record(int pause, int total)
        {
            for (long slot = 0; slot < total; slot++)
            {
                bool frame = slot == 0 || slot > pause;

                // A run behind real time still makes every copy due before the slot.
                while (Elapsed < TimeSpan.FromSeconds((double)slot / Fps) || (frame && !encoder.IsReadyForVideo) || (copyEvery > 0 && _lastVideo >= 0 && _lastVideo + copyEvery < slot))
                {
                    encoder.ThrowIfFailed();
                    Assert.True(Elapsed < TimeSpan.FromSeconds(((double)slot / Fps) + 30), "No progress within thirty seconds.");
                    if (!TryCopy(slot))
                    {
                        Thread.Yield();
                    }
                }

                if (frame)
                {
                    Array.Fill(pixels, (byte)((slot % 64) * 4));
                    Append(slot, "frame", () => encoder.CaptureAndSubmit(slot, Fps));
                }
            }

            _audio.AdvanceSilenceTo(RecordingAudioTimeline.FrameSamplePosition(total, Fps));
            encoder.EndVideo();
            _audio.Finish();
        }

        // Writes the silence up to now, but not past the next copy's slot while copies are on; makes the copy once its time
        // has come and the encoder is ready.
        private bool TryCopy(long slot)
        {
            long now = (long)(Elapsed.TotalSeconds * RecordingAudioTimeline.SampleRate);
            if (copyEvery > 0 && _lastVideo >= 0)
            {
                long copy = _lastVideo + copyEvery;
                if (now >= RecordingAudioTimeline.FrameSamplePosition(copy, Fps) && copy < slot && encoder.IsReadyForVideo)
                {
                    Append(copy, "re-appended copy", () => encoder.SubmitHeld(copy, Fps));
                    return true;
                }

                now = Math.Min(now, RecordingAudioTimeline.FrameSamplePosition(copy, Fps));
            }

            _audio.AdvanceSilenceTo(now);
            return false;
        }

        private void Append(long slot, string kind, Action submit)
        {
            double audioSeconds = (double)_audio.WrittenPosition / RecordingAudioTimeline.SampleRate;
            double lastSeconds = (double)_lastVideo / Fps;
            string line = string.Create(CultureInfo.InvariantCulture, $"{Elapsed.TotalSeconds:F3}s {kind} at slot {slot} ({(double)slot / Fps:F3} s): audio written {audioSeconds:F3} s, last video {lastSeconds:F3} s, audio lead {audioSeconds - lastSeconds:F3} s");
            try
            {
                submit();
                _lastVideo = slot;
                Lines.Add(line + "; " + encoder.ProbeWriterState);
                if (ProgressPath is { } progress && Lines.Count % 30 == 0)
                {
                    ServiceLookup.Get<IFileWriter>().WriteAllText(progress, line);
                }
            }
            catch (RecordingException)
            {
                Lines.Add(line + "; APPEND FAILED; " + encoder.ProbeWriterState);
                throw;
            }
        }
    }

    /// <summary>
    /// The BGRA frame every recording buffer is filled from, pinned for the test: each buffer the window captures into is
    /// first given these pixels, the content the recording encodes, as the encoder's own CPU copy gave them before.
    /// </summary>
    private sealed class CapturedPixels : IDisposable
    {
        private readonly GCHandle _pin;

        private CapturedPixels(int width, int height)
        {
            Pixels = new byte[width * height * 4];
            Stride = width * 4;
            _pin = GCHandle.Alloc(Pixels, GCHandleType.Pinned);
        }

        /// <summary>Gets the pixels, which the test changes between frames.</summary>
        internal byte[] Pixels { get; }

        private int Stride { get; }

        public void Dispose() => _pin.Free();

        /// <summary>Pins a frame of the size and has the layer's pixel buffers filled from it at every capture.</summary>
        /// <param name="layer">The test's layer.</param>
        /// <param name="width">The frame width.</param>
        /// <param name="height">The frame height.</param>
        /// <returns>The pinned frame, released when disposed.</returns>
        internal static CapturedPixels Fill(TestLayer layer, int width, int height)
        {
            var pixels = new CapturedPixels(width, height);
            _ = layer.Wrap<IPixelBuffer>(real => new FilledPixelBuffer(real, pixels));
            return pixels;
        }

        /// <summary>The real pixel buffers, each filled from the pinned frame when the window asks for its surface to capture into.</summary>
        private sealed class FilledPixelBuffer(IPixelBuffer real, CapturedPixels pixels) : IPixelBuffer
        {
            public nint Surface(PixelBufferState buffer)
            {
                real.CopyFrom(buffer, pixels._pin.AddrOfPinnedObject(), pixels.Stride);
                return real.Surface(buffer);
            }

            public void CopyFrom(PixelBufferState buffer, nint bgra, int stride) => real.CopyFrom(buffer, bgra, stride);

            public PixelBufferState Retain(PixelBufferState buffer) => real.Retain(buffer);
        }
    }
}
