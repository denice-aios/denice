// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.MacOS.Desktop;
using Denice.CrossPlatform.MacOS.Native;
using Denice.CrossPlatform.MacOS.Native.Hardware.Recording;
using Denice.CrossPlatform.MacOS.Recording;
using Denice.Desktop.Frames;
using Denice.Desktop.Recording;
using Denice.TestHelpers;
using FluentAssertions;
using SkiaSharp;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The macOS encoder's own parts against a writer with no encoder, capturing from the desktop window over a GPU window
/// with no GPU: the writer and AAC input it starts, the frame capture into a pool buffer kept until the next capture, the
/// pool's backpressure and failures as readiness, the writer's errors as <see cref="RecordingException"/>, finalization
/// and cancel, and one recording through the shared pipeline. The recording rules themselves are the pipeline's
/// (<see cref="RecordingPipelineTests"/>). Not hardware tests: they run on every Mac leg.
/// </summary>
public sealed class MacVideoEncoderTests : IDisposable
{
    private const string Destination = "/recordings/out.mp4";
    private const string WriterError = "fake encoder error (FakeDomain 7). details";
    private static readonly SKSizeI Size = new(64, 64);
    private readonly PacingClock _clock = new();
    private readonly FakeVideoWriter _writer = new();
    private readonly FakeAudioInput _audio = new();
    private readonly FakeMetalWindow _gpu = new();
    private readonly FakeCocoaEventLoop _cocoa = new();
    private readonly List<RecordedAudioState> _audioMadeFrom = [];

    public void Dispose()
    {
        _gpu.Dispose();
        _writer.Release();
        _clock.Dispose();
    }

    [Fact]
    public void TheWriterIsCreatedForTheDestinationAndStartedAtSixtyFramesWithTheAudioInput()
    {
        using TestLayer layer = Begin();
        using MacGpuWindow window = Window(layer);

        using MacVideoEncoder encoder = Start();

        _writer.Opened.Should().Be(new FakeVideoWriter.OpenedWriter(Destination, 64, 64));
        _writer.StartedFps.Should().Be(FrameClock.DefaultFramesPerSecond);
        encoder.Name.Should().Be("AVFoundation H.264");
        encoder.Audio.Should().BeSameAs(_audio);
        _audioMadeFrom.Should().ContainSingle().Which.Input.Should().BeSameAs(_writer.AudioInput, "the audio is the writer's own AAC input");
    }

    [Fact]
    public void AWriterThatCannotStartFailsWithItsErrorAndReleasesEverything()
    {
        using TestLayer layer = Begin();
        _writer.StartResult = false;

        Action start = () => Start().Dispose();

        start.Should().Throw<RecordingException>().WithMessage("Cannot start MP4 recording: " + WriterError);
        _writer.WriterReleased.Should().BeTrue();
        _writer.AudioReleased.Should().BeTrue();
    }

    [Fact]
    public void AnAudioInputTheWriterRejectsFailsCreation()
    {
        using TestLayer layer = Begin();
        _writer.AcceptsInput = false;

        Action start = () => Start().Dispose();

        start.Should().Throw<IOException>().WithMessage("*cannot accept AAC audio*");
        _writer.WriterReleased.Should().BeTrue();
    }

    [Fact]
    public void ACaptureCopiesThePresentedFrameIntoAPoolBufferAppendedAtItsOwnSlot()
    {
        using TestLayer layer = Begin();
        using MacGpuWindow window = Window(layer);
        MacVideoEncoder encoder = Start();
        encoder.IsReadyForVideo.Should().BeTrue();

        CaptureAndSubmit(encoder, window, 0);

        _writer.Appended.Should().Equal(0);
        _gpu.SharedWrites.Should().ContainSingle("the frame is copied once").Which.Should().Be(
            new FakeMetalWindow.SharedWrite(_writer.Buffers.Single().Surface, Size.Width, Size.Height),
            "the frame is copied at the size the encoder started with, not the window's");
        _writer.LiveReferences.Should().Be(1, "the encoder keeps the last captured frame until the next capture");

        CaptureAndSubmit(encoder, window, 3);

        _writer.Appended.Should().Equal([0L, 3L], "slots 1 and 2 get no copy: frame 0 stays on screen until frame 3");
        _writer.Buffers.Should().HaveCount(2);
        _writer.Buffers[0].References.Should().Be(0, "a newer capture replaces the last one");
        _writer.LiveReferences.Should().Be(1);
        encoder.Dispose();
        _writer.LiveReferences.Should().Be(0);
    }

    [Fact]
    public void ACaptureIsCopiedWithoutWaitingAndHandedOverOnlyOnceTheWindowSignalsItsFrame()
    {
        using TestLayer layer = Begin();
        using MacGpuWindow window = Window(layer);
        using MacVideoEncoder encoder = Start();
        _gpu.HoldGpu = true;

        encoder.Capture(0);
        window.SignalFrame(0);
        encoder.Capture(1);
        window.SignalFrame(1);

        _gpu.SharedWrites.Should().HaveCount(2, "both copies were submitted while the GPU was still busy");
        encoder.IsCaptured(0).Should().BeFalse("the GPU has not finished frame 0");
        _gpu.FinishGpu();
        encoder.IsCaptured(0).Should().BeTrue();
        encoder.IsCaptured(1).Should().BeTrue();
        FluentActions.Invoking(() => encoder.Submit(1, 60)).Should().Throw<RecordingException>().WithMessage("The frame handed to the encoder is not its oldest capture.");
        encoder.Submit(0, 60);
        encoder.Submit(1, 60);
        _writer.Appended.Should().Equal(0, 1);
    }

    [Fact]
    public void APoolAtItsAllocationThresholdIsBackpressureAndTheNextReadyBufferIsReservedForTheFrame()
    {
        using TestLayer layer = Begin();
        using MacGpuWindow window = Window(layer);
        using MacVideoEncoder encoder = Start();
        _writer.QueuePoolStatuses(MacVideoEncoder.AllocationThresholdExceeded);

        encoder.IsReadyForVideo.Should().BeFalse();
        encoder.ThrowIfFailed();
        encoder.IsReadyForVideo.Should().BeTrue();
        encoder.IsReadyForVideo.Should().BeTrue();

        _writer.Buffers.Should().ContainSingle("the reserved buffer is kept for the next frame");
        CaptureAndSubmit(encoder, window, 0);
        _writer.Buffers.Should().ContainSingle();
        _writer.Appended.Should().Equal(0);
    }

    [Fact]
    public void AnyOtherPoolStatusIsAFailure()
    {
        using TestLayer layer = Begin();
        using MacVideoEncoder encoder = Start();
        _writer.QueuePoolStatuses(-6660);

        encoder.IsReadyForVideo.Should().BeFalse();
        Action check = encoder.ThrowIfFailed;

        check.Should().Throw<RecordingException>().WithMessage("Cannot allocate recording pixel buffer: -6660.");
    }

    [Fact]
    public void AFinishedCaptureWaitsForTheInputToTakeItAndAStoppedWriterIsItsFailure()
    {
        using TestLayer layer = Begin();
        using MacGpuWindow window = Window(layer);
        using MacVideoEncoder encoder = Start();
        encoder.Capture(0);
        window.SignalFrame(0);
        _writer.ReadyForVideo = () => false;

        encoder.IsCaptured(0).Should().BeFalse("AVFoundation ends the process when a frame is appended while its input is not ready");
        _writer.ReadyForVideo = () => true;
        encoder.IsCaptured(0).Should().BeTrue();
        _writer.Writing = false;

        Action ask = () => encoder.IsCaptured(0);
        ask.Should().Throw<RecordingException>().WithMessage("Recording encoder stopped: " + WriterError);
        _writer.Appended.Should().BeEmpty();
    }

    [Fact]
    public void ReadinessFollowsTheVideoInputAndAStoppedWriterIsAFailure()
    {
        using TestLayer layer = Begin();
        using MacVideoEncoder encoder = Start();
        _writer.ReadyForVideo = () => false;

        encoder.IsReadyForVideo.Should().BeFalse();
        _writer.Buffers.Should().BeEmpty("no buffer is reserved while the input is not ready");
        encoder.ThrowIfFailed();
        _writer.Writing = false;

        encoder.IsReadyForVideo.Should().BeFalse();
        Action check = encoder.ThrowIfFailed;
        check.Should().Throw<RecordingException>().WithMessage("Recording encoder stopped: " + WriterError);
    }

    [Fact]
    public void AnAppendTheWriterRefusesFailsWithItsErrorAndReleasesTheBuffer()
    {
        using TestLayer layer = Begin();
        using MacGpuWindow window = Window(layer);
        using MacVideoEncoder encoder = Start();
        _writer.AppendResult = false;

        Action capture = () => CaptureAndSubmit(encoder, window, 0);

        capture.Should().Throw<RecordingException>().WithMessage("Cannot append recording frame: " + WriterError);
        _writer.LiveReferences.Should().Be(0);
    }

    [Fact]
    public void ACopyFailureIsARecordingFailureAndReleasesTheBuffer()
    {
        using TestLayer layer = Begin();

        // The window has presented no frame yet, so it cannot copy one into the buffer.
        using MacGpuWindow window = Window(layer, present: false);
        using MacVideoEncoder encoder = Start();

        Action capture = () => encoder.Capture(0);

        capture.Should().Throw<RecordingException>().WithMessage("No completed window frame is available for recording.").WithInnerException<IOException>();
        _writer.LiveReferences.Should().Be(0);
        _writer.Appended.Should().BeEmpty();
    }

    [Fact]
    public void FinishingEndsTheVideoAndFinalizesAndARefusedFinalizationNamesTheFragments()
    {
        using TestLayer layer = Begin();
        using MacVideoEncoder encoder = Start();

        encoder.EndVideo();
        encoder.FinishWriting().Should().BeTrue();
        _writer.FinishResult = false;
        Action finish = () => encoder.FinishWriting();

        _writer.VideoFinished.Should().BeTrue();
        finish.Should().Throw<RecordingException>().WithMessage($"Cannot finalize recording at {Destination}: {WriterError}");
    }

    [Fact]
    public void CancellingCancelsWritingAndClosingReleasesEverythingOnce()
    {
        using TestLayer layer = Begin();
        MacVideoEncoder encoder = Start();

        encoder.Cancel();
        encoder.Close();
        encoder.Close();

        _writer.Cancelled.Should().BeTrue();
        _writer.VideoFinished.Should().BeFalse();
        _writer.WriterReleased.Should().BeTrue();
        _writer.AudioReleased.Should().BeTrue();
    }

    [Fact]
    public void OneRecordingThroughThePipelineCapturesFinalizesAndReleasesEveryBuffer()
    {
        using TestLayer layer = Begin();
        using MacGpuWindow window = Window(layer);
        using var encoder = new MacVideoEncoder();
        _ = layer.Use<IVideoEncoder>(encoder);
        RecordingPipeline pipeline = RecordingPipeline.Create();
        _ = pipeline.Start(
            () =>
            {
                encoder.Start(Destination, Size, FrameClock.DefaultFramesPerSecond);
                return encoder;
            },
            _ => { });

        // The frames thread signals each frame after its recording copy, as the core does.
        pipeline.RecordFrame(0);
        window.SignalFrame(0);
        pipeline.RecordFrame(3);
        window.SignalFrame(3);
        pipeline.StopIntake();
        pipeline.Finish();

        _writer.Appended.Should().Equal([0L, 3L], "each frame at its own slot, no copy between them");
        _gpu.SharedWrites.Should().HaveCount(2, "each captured frame is copied once");
        _writer.VideoFinished.Should().BeTrue();
        _writer.WriterReleased.Should().BeTrue();
        _writer.LiveReferences.Should().Be(0, "finishing closes the encoder and releases its last captured frame");
        _audio.Ended.Should().BeTrue();
        _audio.Writes.Should().OnlyContain(write => write.Silent);
        pipeline.RecordingError.Should().BeNull();
        pipeline.AcceptedFrames.Should().Be(2);
    }

    /// <summary>Captures a frame, lets the window signal it as the frames thread does, and hands it to the encoder.</summary>
    private static void CaptureAndSubmit(MacVideoEncoder encoder, MacGpuWindow window, long frameIndex)
    {
        encoder.Capture(frameIndex);
        window.SignalFrame(frameIndex);
        encoder.IsCaptured(frameIndex).Should().BeTrue();
        encoder.Submit(frameIndex, 60);
    }

    /// <summary>Starts an encoder for the destination at the test's size.</summary>
    private static MacVideoEncoder Start()
    {
        var encoder = new MacVideoEncoder();
        encoder.Start(Destination, Size, FrameClock.DefaultFramesPerSecond);
        return encoder;
    }

    /// <summary>
    /// Begins the test's layer: the encoder gets this test's clock, writer, pool buffers, Core Media and audio input, and
    /// any other service fails.
    /// </summary>
    private TestLayer Begin() => TestLookup.Begin(Unfaked.Fail)
        .Use<TimeProvider>(_clock)
        .Use<IVideoWriter>(_writer)
        .Use(FakePixelBuffer.NewService())
        .Use<ICoreMedia>(new NoCoreMedia())
        .Use<RecordedAudioMaker>(state =>
        {
            _audioMadeFrom.Add(state);
            return _audio;
        });

    /// <summary>Opens the desktop window the encoder captures, registered on the layer, with one presented frame unless told not to.</summary>
    private MacGpuWindow Window(TestLayer layer, bool present = true)
    {
        MacGpuWindow window = _gpu.OpenWindow(layer, _cocoa);
        _ = layer.Use(window).Use<IDesktopWindow>(window).Use<IWindowFrames>(window);
        if (present)
        {
            using OrbScene scene = OrbScene.Create((width, height) => SKSurface.Create(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul)));
            SKSizeI size = window.PixelSize;
            window.Present(0, new SceneLayout(scene, window.PointSize, SKRect.Create(size.Width, size.Height), size, null, null, null, default, OrbPose.AtRest(OrbLook.Idle)), toScreen: true);
        }

        return window;
    }

    /// <summary>Core Media with no audio encoder: the PCM format the AAC input is made with is an empty handle.</summary>
    private sealed class NoCoreMedia : ICoreMedia
    {
        public long HostNanoseconds() => throw new NotSupportedException();

        public long HostTimeToNanoseconds(ulong hostTime) => throw new NotSupportedException();

        public int CreatePcmFormat(int sampleRate, int channels, out RetainedObject format)
        {
            format = RetainedObject.Own(0, RetainedObject.Release.CoreFoundation);
            return 0;
        }

        public int CreatePcmSampleBuffer(RetainedObject format, ReadOnlySpan<float> interleaved, int channels, long samplePosition, int sampleRate, out RetainedObject sampleBuffer) =>
            throw new NotSupportedException();
    }
}
