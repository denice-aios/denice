// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Linux.Desktop;
using Denice.CrossPlatform.Linux.Native.Hardware.Recording;
using Denice.CrossPlatform.Linux.Recording;
using Denice.Desktop.Recording;
using Denice.TestHelpers;
using FluentAssertions;
using Microsoft.Win32.SafeHandles;
using SkiaSharp;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The Linux encoder's own parts against GStreamer and CUDA with no hardware: the graph it builds, the capture queued into
/// device memory on the CUDA stream, handed over only once its CUDA event says the copy is done and kept until the next
/// frame, each frame pushed once at its own slot with skipped slots getting no copy, the pooled device storage and copy
/// events, frame times in nanoseconds, readiness (queued
/// below 3, retained below 6), error latching as <see cref="RecordingException"/>, the end-of-stream wait and state waits,
/// the start-up cleanup aggregate, and one recording through the shared pipeline. The recording rules themselves are the
/// pipeline's (<see cref="RecordingPipelineTests"/>). The frames come from the real desktop window on a fake GPU, and the
/// destination from a fake recording file. Not hardware tests: they run on every Linux leg.
/// </summary>
public sealed class LinuxVideoEncoderTests
{
    private const string Destination = "/recordings/linux.mp4";
    private const ulong FrameDuration = 16_666_666;
    private readonly FakeEglGraphics _egl = new();
    private readonly FakeCudaDriver _driver = new();
    private readonly FakeGstMedia _media = new();
    private readonly List<string> _files = [];
    private readonly List<string> _skips = [];
    private Exception? _skipFailure;

    [Fact]
    public void StartUpBuildsTheVideoAndAudioGraphAndPlaysItOnTheSharedContext()
    {
        using EncoderLayer layer = Begin();
        LinuxVideoEncoder encoder = layer.Start();

        _media.Calls.Should().ContainInOrder(
            "Add hardware-video-encoder",
            "Create appsrc from libgstapp.so as compositor-input",
            "Create h264parse from libgstvideoparsersbad.so as video-parser",
            "Create queue from libgstcoreelements.so as encoded-video-queue",
            "Create mp4mux from libgstisomp4.so as recording-muxer",
            "Create fdsink from libgstcoreelements.so as recording-output",
            "Create appsrc from libgstapp.so as browser-audio-input",
            "Create aacparse from libgstaudioparsers.so as audio-parser",
            "Configure compositor-input 3: " + GstHardwareEncoder.InputCaps(64, 48, 60),
            "Configure browser-audio-input 0: " + GstAudioBranch.Caps(48_000, 2),
            "Set hardware-video-encoder bframes=0",
            "Set hardware-video-encoder rc-lookahead=0",
            "Set recording-output sync=False",
            "Set recording-output async=False",
            "Set recording-output fd",
            "Link compositor-input > hardware-video-encoder",
            "Link hardware-video-encoder > video-parser",
            "Link video-parser > encoded-video-queue",
            "Link encoded-video-queue > recording-muxer",
            "Link recording-muxer > recording-output",
            "Link browser-audio-input > audio-converter",
            "Link audio-parser > recording-muxer",
            "SetState 2",
            "SetState 4");
        _media.StateTimeouts.Should().Equal(GstRecordingGraph.StateTimeout);
        GstRecordingGraph.StateTimeout.Should().Be(5_000_000_000);
        encoder.Name.Should().Be("nvcudah264enc");
        encoder.Audio.Should().BeOfType<GstAudioInput>();
        _files.Should().Equal(Destination);
    }

    [Theory]
    [InlineData(0L, 60, 0UL, 16_666_666UL)]
    [InlineData(1L, 60, 16_666_666UL, 16_666_667UL)]
    [InlineData(60L, 60, 1_000_000_000UL, 16_666_666UL)]
    [InlineData(100L, 50, 2_000_000_000UL, 20_000_000UL)]
    public void AFrameTimeIsItsSlotInNanosecondsAndItsDurationNeverDrifts(long frameIndex, int fps, ulong time, ulong duration)
    {
        LinuxVideoEncoder.FrameTime(frameIndex, fps).Should().Be(time);
        LinuxVideoEncoder.FrameDuration(frameIndex, fps).Should().Be(duration);
    }

    [Fact]
    public void ACapturedFrameIsCopiedOnceAndPushedOnceAtItsOwnSlot()
    {
        using EncoderLayer layer = Begin();
        LinuxVideoEncoder encoder = layer.Start();

        CaptureAndSubmit(encoder, 120);

        _media.Frames.Select(frame => (frame.Timestamp, frame.Duration)).Should().Equal((2_000_000_000UL, FrameDuration));
        _driver.Calls.Count(call => string.Equals(call, "Allocate", StringComparison.Ordinal)).Should().Be(1);
        _driver.Live.Should().ContainSingle();

        CaptureAndSubmit(encoder, 123);
        _media.Frames.Select(frame => frame.Timestamp).Should().Equal([2_000_000_000UL, 2_050_000_000UL], "slots 121 and 122 get no copy: frame 120 stays on screen until frame 123");
        _driver.Calls.Count(call => string.Equals(call, "CopyArrayToDeviceAsync", StringComparison.Ordinal)).Should().Be(2, "a skipped slot is never copied");
        _driver.Live.Should().HaveCount(2, "GStreamer still holds the replaced frame");
        encoder.Readiness.Should().Contain("CUDA frames held 2/6");
        _media.ReleaseFrames();

        encoder.Readiness.Should().Contain("CUDA frames held 1/6", "the replaced frame is released by its last native reference; the new one is kept until the next frame");
        CaptureAndSubmit(encoder, 124);
        _driver.Calls.Count(call => string.Equals(call, "Allocate", StringComparison.Ordinal)).Should().Be(2, "the released frame's storage is reused");
        _driver.Calls.Should().NotContain("Free", "no storage is freed while recording at one size");
    }

    [Fact]
    public void ACaptureQueuesItsCopyWithoutWaitingAndIsHandedOverOnlyOnceItsEventSaysTheCopyIsDone()
    {
        using EncoderLayer layer = Begin();
        LinuxVideoEncoder encoder = layer.Start();
        _driver.Calls.Clear();
        _driver.Statuses["QueryEvent"] = LinuxCudaContext.NotReady;

        encoder.Capture(7);

        _driver.Calls.Should().Equal("Push", "RegisterImage", "Map", "MappedArray", "Allocate", "CopyArrayToDeviceAsync", "Unmap", "CreateEvent", "RecordEvent", "Pop");
        encoder.IsCaptured(7).Should().BeFalse("the copy's event has not passed");
        _driver.Calls.Should().NotContain("Synchronize", "nothing waits for the GPU on the frames thread");
        _driver.Statuses.Clear();
        encoder.IsCaptured(7).Should().BeTrue();
        encoder.Submit(7, 60);
        _media.Frames.Should().ContainSingle().Which.Timestamp.Should().Be(116_666_666UL);
    }

    [Fact]
    public void TheRecordedTextureIsRegisteredOnceAndTheCopyEventsAreReused()
    {
        using EncoderLayer layer = Begin();
        LinuxVideoEncoder encoder = layer.Start();

        CaptureAndSubmit(encoder, 0);
        CaptureAndSubmit(encoder, 1);
        CaptureAndSubmit(encoder, 2);

        _driver.Calls.Count(call => string.Equals(call, "RegisterImage", StringComparison.Ordinal)).Should().Be(1);
        _driver.Calls.Count(call => string.Equals(call, "CreateEvent", StringComparison.Ordinal)).Should().Be(1, "a finished copy returns its event to the pool");
        _driver.Calls.Count(call => string.Equals(call, "RecordEvent", StringComparison.Ordinal)).Should().Be(3);
    }

    [Fact]
    public void OnlyTheOldestCaptureIsHandedOver()
    {
        using EncoderLayer layer = Begin();
        LinuxVideoEncoder encoder = layer.Start();
        encoder.Capture(4);

        Action submit = () => encoder.Submit(5, 60);
        Action ask = () => encoder.IsCaptured(5);

        submit.Should().Throw<RecordingException>().WithMessage("Frame 5 is not the encoder's oldest capture.");
        ask.Should().Throw<RecordingException>().WithMessage("Frame 5 is not the encoder's oldest capture.");
        _media.Frames.Should().BeEmpty();
    }

    [Fact]
    public void ClosingFreesCapturesThatWereNeverHandedOver()
    {
        using EncoderLayer layer = Begin();
        LinuxVideoEncoder encoder = layer.Start();
        encoder.Capture(0);
        encoder.Capture(1);
        _driver.Live.Should().HaveCount(2);

        encoder.Close();

        _driver.Live.Should().BeEmpty();
        _driver.ContextsReleased.Should().Be(1);
    }

    [Fact]
    public void ACudaTeardownFailureFailsTheCloseAndKeepsTheContextForTheNextClose()
    {
        using EncoderLayer layer = Begin();
        LinuxVideoEncoder encoder = layer.Start();
        _driver.Statuses["DestroyStream"] = 4;

        Action close = encoder.Close;

        close.Should().Throw<InvalidOperationException>().WithMessage("The recording's CUDA context could not be torn down; it remains retained.")
            .WithInnerException<InvalidOperationException>().WithMessage("CUDA could not destroy the copy stream; driver status 4.");
        _driver.ContextsReleased.Should().Be(0);
        _driver.Statuses.Clear();
        encoder.Close();
        _driver.ContextsReleased.Should().Be(1);
    }

    [Fact]
    public void AFrameOfAnotherSizeIsRefused()
    {
        using EncoderLayer layer = Begin();
        LinuxVideoEncoder encoder = layer.Start();
        layer.Window.StartRecording(new SKSizeI(32, 48));
        FakeEglGraphics.Present(layer.Window, 0);

        Action capture = () => CaptureAndSubmit(encoder, 0);

        capture.Should().Throw<RecordingException>().WithMessage("The recording frame must match the encoder's dimensions.");
        _media.Frames.Should().BeEmpty();
    }

    [Fact]
    public void ReadinessIsAShortInputQueueAndFewerThanSixRetainedDeviceFrames()
    {
        using EncoderLayer layer = Begin();
        LinuxVideoEncoder encoder = layer.Start();
        encoder.IsReadyForVideo.Should().BeTrue();
        _media.QueuedVideoBuffers = LinuxVideoEncoder.MaximumQueuedFrames;
        encoder.IsReadyForVideo.Should().BeFalse();
        _media.QueuedVideoBuffers = LinuxVideoEncoder.MaximumQueuedFrames - 1;
        encoder.IsReadyForVideo.Should().BeTrue();

        for (long frame = 0; frame < LinuxVideoEncoder.MaximumOutstandingFrames; frame++)
        {
            CaptureAndSubmit(encoder, frame);
        }

        encoder.IsReadyForVideo.Should().BeFalse("six device frames are still retained");
        _media.ReleaseFrames();
        encoder.IsReadyForVideo.Should().BeTrue();
        LinuxVideoEncoder.MaximumQueuedFrames.Should().Be(3);
        LinuxVideoEncoder.MaximumOutstandingFrames.Should().Be(6);
    }

    [Fact]
    public void AFrameGstreamerCouldNotTakeIsFreedAndIsARecordingFailure()
    {
        using EncoderLayer layer = Begin();
        LinuxVideoEncoder encoder = layer.Start();
        _media.FrameBufferFails = true;

        Action capture = () => CaptureAndSubmit(encoder, 0);

        capture.Should().Throw<RecordingException>().WithMessage("GStreamer could not allocate a recording buffer.");
        encoder.Readiness.Should().Contain("CUDA frames held 0/6");
        encoder.Close();
        _driver.Live.Should().BeEmpty();
    }

    [Fact]
    public void ARefusedPushLatchesTheFailureAndKeepsTheFrameGstreamerTook()
    {
        using EncoderLayer layer = Begin();
        LinuxVideoEncoder encoder = layer.Start();
        _media.FrameFlow = -2;

        Action capture = () => CaptureAndSubmit(encoder, 0);

        Exception first = capture.Should().Throw<RecordingException>().WithMessage("GStreamer could not queue a CUDA frame; flow status -2.").Which.InnerException!;
        _media.Frames.Should().ContainSingle().Which.Frame.Should().Match<LinuxCudaContext.DeviceFrame>(frame => frame.IsNativeOwned);
        Action check = encoder.ThrowIfFailed;
        check.Should().Throw<RecordingException>().WithMessage("Linux recording failed.").Which.InnerException!.InnerException.Should().BeSameAs(first);
    }

    [Theory]
    [InlineData("nvh264enc0: encode session failed", "nvh264enc0: encode session failed")]
    [InlineData(null, "The native hardware encoding pipeline failed.")]
    public void ABusErrorFailsTheNextCheckAndStaysLatched(string? text, string message)
    {
        using EncoderLayer layer = Begin();
        LinuxVideoEncoder encoder = layer.Start();
        _media.Post(GstRecordingGraph.ErrorMessage, text);

        Action check = encoder.ThrowIfFailed;

        check.Should().Throw<RecordingException>().WithMessage(message);
        check.Should().Throw<RecordingException>().WithMessage("Linux recording failed.").Which.InnerException!.InnerException!.Message.Should().Be(message);
        _media.Calls.Should().Contain("ReleaseMessage");
    }

    [Fact]
    public void AnEndOfStreamBeforeFinalizationIsAFailure()
    {
        using EncoderLayer layer = Begin();
        LinuxVideoEncoder encoder = layer.Start();
        _media.Post(GstRecordingGraph.EndMessage);

        Action check = encoder.ThrowIfFailed;

        check.Should().Throw<RecordingException>().WithMessage("The native recording pipeline ended before the requested finalization.");
    }

    [Fact]
    public void ANativeReleaseFailureFailsTheRecording()
    {
        using EncoderLayer layer = Begin();
        LinuxVideoEncoder encoder = layer.Start();
        CaptureAndSubmit(encoder, 0);
        ((LinuxCudaContext.DeviceFrame)_media.Frames[0].Frame).RecordReleaseFailure(new InvalidOperationException("release failed"));

        Action check = encoder.ThrowIfFailed;

        check.Should().Throw<RecordingException>().WithMessage("Linux recording failed.").Which.InnerException!.InnerException!.Message.Should().Be("release failed");
    }

    [Fact]
    public void FinishingEndsTheVideoOnceWaitsForTheMuxerWithoutANativeBoundStopsTheGraphAndFreesTheLastFrame()
    {
        using EncoderLayer layer = Begin();
        LinuxVideoEncoder encoder = layer.Start();
        CaptureAndSubmit(encoder, 0);
        _media.ReleaseFrames();
        _media.MessagesOnlyWhenWaiting = true;
        _media.Post(GstRecordingGraph.EndMessage);
        _media.Calls.Clear();

        encoder.EndVideo();
        encoder.EndVideo();
        encoder.Audio.Complete();
        encoder.FinishWriting().Should().BeTrue();

        _media.Calls.Should().ContainInOrder("EndStream compositor-input", "EndStream browser-audio-input", "SetState 1", "Skip audio priming");
        _media.Calls.Count(call => string.Equals(call, "EndStream compositor-input", StringComparison.Ordinal)).Should().Be(1);
        _skips.Should().Equal("skip 1024 frames at 48000 Hz, file open True, pipeline released True");
        _media.PopTimeouts.Should().Contain(GstRecordingGraph.Unbounded);
        GstRecordingGraph.Unbounded.Should().Be(ulong.MaxValue, "the recording pipeline's thirty-second timeout bounds the wait");
        _media.Released.Should().Contain(["bus", "pipeline:denice-video-recording", "hardware-video-encoder"]);
        layer.File!.IsClosed.Should().BeTrue();
        _driver.Live.Should().ContainSingle("the released frame's storage stays pooled until the encoder closes");
        Action capture = () => CaptureAndSubmit(encoder, 1);
        capture.Should().Throw<RecordingException>().WithMessage("The Linux recording stream has ended.");
    }

    [Fact]
    public void AFinishedFileWhoseEncoderDelayCannotBeSkippedFailsFinalizationAndIsStillClosed()
    {
        using EncoderLayer layer = Begin();
        LinuxVideoEncoder encoder = layer.Start();
        CaptureAndSubmit(encoder, 0);
        _media.ReleaseFrames();
        _media.MessagesOnlyWhenWaiting = true;
        _media.Post(GstRecordingGraph.EndMessage);
        encoder.EndVideo();
        _skipFailure = new InvalidOperationException("The recording's MP4 has no audio track to skip the encoder's start delay in.");

        Action finish = () => encoder.FinishWriting();

        finish.Should().Throw<RecordingException>().WithMessage("The recording's MP4 has no audio track to skip the encoder's start delay in.");
        layer.File!.IsClosed.Should().BeTrue();
        _media.Released.Should().Contain(["bus", "pipeline:denice-video-recording", "hardware-video-encoder"]);
    }

    [Fact]
    public void AFailedRecordingIsNotEditedAndReportsItsOwnFailure()
    {
        using EncoderLayer layer = Begin();
        LinuxVideoEncoder encoder = layer.Start();
        CaptureAndSubmit(encoder, 0);
        _media.MessagesOnlyWhenWaiting = true;
        _media.Post(GstRecordingGraph.EndMessage);
        encoder.EndVideo();
        ((LinuxCudaContext.DeviceFrame)_media.Frames[0].Frame).RecordReleaseFailure(new InvalidOperationException("release failed"));

        Action finish = () => encoder.FinishWriting();

        finish.Should().Throw<RecordingException>().WithMessage("Linux recording failed.");
        _skips.Should().BeEmpty();
        layer.File!.IsClosed.Should().BeTrue();
    }

    [Fact]
    public void AMuxerThatStopsWithoutAnEndOfStreamFailsFinalization()
    {
        using EncoderLayer layer = Begin();
        LinuxVideoEncoder encoder = layer.Start();
        CaptureAndSubmit(encoder, 0);
        encoder.EndVideo();

        Action finish = () => encoder.FinishWriting();

        finish.Should().Throw<RecordingException>().WithMessage("The Linux MP4 muxer stopped without an end of stream.");
    }

    [Fact]
    public void AnErrorWhileFinishingFailsWithItsText()
    {
        using EncoderLayer layer = Begin();
        LinuxVideoEncoder encoder = layer.Start();
        CaptureAndSubmit(encoder, 0);
        _media.MessagesOnlyWhenWaiting = true;
        _media.Post(GstRecordingGraph.ErrorMessage, "mp4mux: not negotiated");
        encoder.EndVideo();

        Action finish = () => encoder.FinishWriting();

        finish.Should().Throw<RecordingException>().WithMessage("mp4mux: not negotiated");
    }

    [Fact]
    public void FramesTheEncoderStillHoldsAfterTheMuxerFinishedFailFinalization()
    {
        using EncoderLayer layer = Begin();
        LinuxVideoEncoder encoder = layer.Start();
        CaptureAndSubmit(encoder, 0);
        _media.HoldsFramesAfterStop = true;
        _media.MessagesOnlyWhenWaiting = true;
        _media.Post(GstRecordingGraph.EndMessage);
        encoder.EndVideo();

        Action finish = () => encoder.FinishWriting();

        finish.Should().Throw<RecordingException>().WithMessage("The Linux encoder has not released all device frames.");
    }

    [Fact]
    public void ACancelledRecordingStopsTheGraphWithoutAnEndOfStream()
    {
        using EncoderLayer layer = Begin();
        LinuxVideoEncoder encoder = layer.Start();
        _media.Calls.Clear();

        encoder.Cancel();

        _media.Calls.Should().Contain("SetState 1").And.NotContain(call => call.StartsWith("EndStream", StringComparison.Ordinal));
        _skips.Should().BeEmpty("a cancelled recording has no finished file to edit");
        _media.Released.Should().Contain("pipeline:denice-video-recording");
        layer.File!.IsClosed.Should().BeTrue();
    }

    [Fact]
    public void AStartUpFailureReleasesEverythingItCreated()
    {
        using EncoderLayer layer = Begin();
        _media.FailingLinks.Add("video-parser");

        Action start = () => layer.Start();

        start.Should().Throw<NotSupportedException>().WithMessage("The selected hardware elements cannot negotiate the requested recording pipeline.");
        _media.Released.Should().Contain(["bus", "pipeline:denice-video-recording", "hardware-video-encoder"]);
        _driver.ContextsReleased.Should().Be(1);
        layer.File!.IsClosed.Should().BeTrue();
    }

    [Fact]
    public void AStartUpFailureWhoseCleanupAlsoFailsReportsBothAndRetainsTheGraph()
    {
        using EncoderLayer layer = Begin();

        // GetState answers ASYNC: READY never completes, and neither does the cleanup's NULL.
        _media.StateResult = 2;

        Action start = () => layer.Start();

        AggregateException failure = start.Should().Throw<AggregateException>().Which;
        failure.Message.Should().StartWith("Linux encoder startup and native cleanup failed; resources remain retained.");
        failure.InnerExceptions.Should().HaveCount(2).And.AllSatisfy(inner => inner.Message.Should().Be("The Linux media pipeline did not complete its requested state transition."));
        _media.StateTimeouts.Should().AllBeEquivalentTo(GstRecordingGraph.StateTimeout);
        _media.Released.Should().NotContain("pipeline:denice-video-recording");
        _driver.ContextsReleased.Should().Be(0);
    }

    [Fact]
    public void AGraphThatCannotPlayReportsTheBusError()
    {
        using EncoderLayer layer = Begin();
        _media.RejectedStates.Add(GstRecordingGraph.PlayingState);
        _media.Post(GstRecordingGraph.ErrorMessage, "nvh264enc0: no free encoder session");

        Action start = () => layer.Start();

        start.Should().Throw<InvalidOperationException>().WithMessage("nvh264enc0: no free encoder session");
    }

    [Fact]
    public void AGraphThatCannotPlayWithoutABusErrorSaysSo()
    {
        using EncoderLayer layer = Begin();
        _media.RejectedStates.Add(GstRecordingGraph.PlayingState);

        Action start = () => layer.Start();

        start.Should().Throw<InvalidOperationException>().WithMessage("The Linux recording pipeline could not start.");
    }

    [Fact]
    public void OneRecordingThroughThePipelinePushesEachFrameAtItsSlotAndFinalizes()
    {
        using EncoderLayer layer = Begin();
        RecordingPipeline pipeline = RecordingPipeline.Create();
        _ = pipeline.Start(() => layer.Start(), _ => { });

        pipeline.RecordFrame(0);
        pipeline.RecordFrame(3);
        pipeline.StopIntake();
        _media.Frames.Select(frame => frame.Timestamp).Should().Equal([0UL], "frame 3's copy is still pending; the next frame or the finish hands it over");
        _media.MessagesOnlyWhenWaiting = true;
        _media.Post(GstRecordingGraph.EndMessage);
        pipeline.Finish();

        _media.Frames.Select(frame => frame.Timestamp).Should().Equal([0UL, 50_000_000UL], "frame 0 stays on screen until frame 3");
        _media.Frames.Select(frame => frame.Frame).Distinct().Should().HaveCount(2);
        pipeline.RecordingError.Should().BeNull();
        pipeline.AcceptedFrames.Should().Be(2);
        _media.Calls.Should().Contain(["EndStream compositor-input", "EndStream browser-audio-input"]);
        _driver.Live.Should().BeEmpty();
        _driver.ContextsReleased.Should().Be(1, "finishing releases the encoder and its CUDA context");
    }

    // Captures a frame, which the fake CUDA driver reports copied at once, and hands it to the encoder.
    private static void CaptureAndSubmit(LinuxVideoEncoder encoder, long frameIndex)
    {
        encoder.Capture(frameIndex);
        encoder.IsCaptured(frameIndex).Should().BeTrue();
        encoder.Submit(frameIndex, 60);
    }

    // The pacing clock, the fake GPU, CUDA and GStreamer, the fake recording file and the real desktop window (64 x 48) on a
    // layer over production.
    private EncoderLayer Begin()
    {
        TestLayer t = _egl.Begin(Unfaked.Production);
        var layer = new EncoderLayer(t, _media);
        t.Use<TimeProvider>(layer.Clock).Use<ICudaDriver>(_driver).Use<IGstMedia>(_media);
        t.Use<RecordingFileMaker>(path =>
        {
            _files.Add(path);
            layer.File = new SafeFileHandle(5, ownsHandle: false);
            return layer.File;
        });
        t.Use<AudioPrimingSkip>((file, frames, sampleRate) =>
        {
            _skips.Add($"skip {frames} frames at {sampleRate} Hz, file open {!file.IsClosed}, pipeline released {_media.Released.Contains("pipeline:denice-video-recording")}");
            _media.Calls.Add("Skip audio priming");
            if (_skipFailure is not null)
            {
                throw _skipFailure;
            }
        });
        t.Use<IVideoEncoder>(layer.Encoder);
        return layer;
    }

    /// <summary>
    /// One test's encoder on its layer; disposing it frees what GStreamer still holds, closes the encoder, the file and the
    /// window, then ends the layer.
    /// </summary>
    private sealed class EncoderLayer(TestLayer layer, FakeGstMedia media) : IDisposable
    {
        internal PacingClock Clock { get; } = new();

        internal LinuxVideoEncoder Encoder { get; } = new();

        internal LinuxDesktopWindow Window { get; } = FakeEglGraphics.OpenWindow(layer);

        internal SafeFileHandle? File { get; set; }

        public void Dispose()
        {
            media.ReleaseFrames();
            Encoder.Dispose();
            File?.Dispose();
            Window.Dispose();
            layer.Dispose();
            Clock.Dispose();
        }

        // Starts the encoder at the window's size and presents one frame for it to record.
        internal LinuxVideoEncoder Start()
        {
            Encoder.Start(Destination, new SKSizeI(64, 48), FrameClock.DefaultFramesPerSecond);
            FakeEglGraphics.Present(Window, 0);
            return Encoder;
        }
    }
}
