// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Linux.Desktop;
using Denice.CrossPlatform.Linux.Recording;
using Denice.Desktop.Recording;
using FluentAssertions;
using Microsoft.Win32.SafeHandles;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The Linux encoder's own parts against GStreamer and CUDA with no hardware: the graph it builds, the capture into device
/// memory that stays the held frame and is pushed again for held slots, frame times in nanoseconds, readiness (queued
/// below 3, retained below 6), error latching as <see cref="RecordingException"/>, the end-of-stream wait and state waits,
/// the start-up cleanup aggregate, and one recording through the shared pipeline. The recording rules themselves are the
/// pipeline's (<see cref="RecordingPipelineTests"/>). Not hardware tests: they run on every Linux leg.
/// </summary>
public sealed class LinuxVideoEncoderTests : IDisposable
{
    private const string Destination = "/recordings/linux.mp4";
    private const ulong FrameDuration = 16_666_666;
    private readonly PacingClock _clock = new();
    private readonly FakeEglGraphics _egl = new();
    private readonly FakeCudaDriver _driver = new();
    private readonly FakeGstMedia _media = new();
    private readonly LinuxGpuContext _graphics;
    private readonly LinuxOwnedTexture _texture;
    private readonly List<string> _files = [];
    private SafeFileHandle? _file;
    private LinuxVideoEncoder? _encoder;

    public LinuxVideoEncoderTests()
    {
        _graphics = _egl.Open();
        _texture = LinuxOwnedTexture.Create(_graphics, 64, 48);
    }

    public void Dispose()
    {
        _media.ReleaseFrames();
        _encoder?.Dispose();
        _file?.Dispose();
        _texture.Dispose();
        _graphics.Dispose();
        _egl.Dispose();
        _clock.Dispose();
    }

    [Fact]
    public void StartUpBuildsTheVideoAndAudioGraphAndPlaysItOnTheSharedContext()
    {
        LinuxVideoEncoder encoder = Start();

        _media.Calls.Should().ContainInOrder(
            "Add hardware-video-encoder",
            "Create appsrc from libgstapp.so as compositor-input",
            "Create h264parse from libgstvideoparsersbad.so as video-parser",
            "Create queue from libgstcoreelements.so as encoded-video-queue",
            "Create mp4mux from libgstisomp4.so as recording-muxer",
            "Create fdsink from libgstcoreelements.so as recording-output",
            "Create appsrc from libgstapp.so as browser-audio-input",
            "Create aacparse from libgstaudioparsers.so as audio-parser",
            "Configure compositor-input 3: " + GstHardwareEncoder.InputCaps(64, 48),
            "Configure browser-audio-input 0: " + RecordingAudioBranch.Caps,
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
    public void ACapturedFrameIsCopiedOnceAndPushedAgainForEachHeldSlotAtItsOwnTime()
    {
        LinuxVideoEncoder encoder = Start();

        encoder.CaptureAndSubmit(120, 60);
        encoder.SubmitHeld(121, 60);
        encoder.SubmitHeld(122, 60);

        _media.Frames.Select(frame => (frame.Timestamp, frame.Duration)).Should().Equal((2_000_000_000UL, FrameDuration), (2_016_666_666UL, 16_666_667UL), (2_033_333_333UL, 16_666_667UL));
        _media.Frames.Select(frame => frame.Frame).Distinct().Should().ContainSingle("held slots reuse the retained device frame");
        _driver.Calls.Count(call => string.Equals(call, "Allocate", StringComparison.Ordinal)).Should().Be(1);
        _driver.Live.Should().ContainSingle();

        encoder.CaptureAndSubmit(123, 60);
        _driver.Live.Should().HaveCount(2, "GStreamer still holds the replaced frame");
        _media.ReleaseFrames();

        _driver.Live.Should().ContainSingle("the replaced frame is freed by its last native reference; the new one is held");
    }

    [Fact]
    public void AFrameOfAnotherSizeIsRefused()
    {
        using var other = LinuxOwnedTexture.Create(_graphics, 32, 48);
        LinuxVideoEncoder encoder = Start(other);

        Action capture = () => encoder.CaptureAndSubmit(0, 60);

        capture.Should().Throw<RecordingException>().WithMessage("The recording frame must match the encoder's dimensions.");
        _media.Frames.Should().BeEmpty();
    }

    [Fact]
    public void ReadinessIsAShortInputQueueAndFewerThanSixRetainedDeviceFrames()
    {
        LinuxVideoEncoder encoder = Start();
        encoder.IsReadyForVideo.Should().BeTrue();
        _media.QueuedVideoBuffers = GstRecordingGraph.MaximumQueuedFrames;
        encoder.IsReadyForVideo.Should().BeFalse();
        _media.QueuedVideoBuffers = GstRecordingGraph.MaximumQueuedFrames - 1;
        encoder.IsReadyForVideo.Should().BeTrue();

        for (long frame = 0; frame < LinuxVideoEncoder.MaximumOutstandingFrames; frame++)
        {
            encoder.CaptureAndSubmit(frame, 60);
        }

        encoder.IsReadyForVideo.Should().BeFalse("six device frames are still retained");
        _media.ReleaseFrames();
        encoder.IsReadyForVideo.Should().BeTrue();
        GstRecordingGraph.MaximumQueuedFrames.Should().Be(3);
        LinuxVideoEncoder.MaximumOutstandingFrames.Should().Be(6);
    }

    [Fact]
    public void AFrameGstreamerCouldNotTakeIsFreedAndIsARecordingFailure()
    {
        LinuxVideoEncoder encoder = Start();
        _media.FrameBufferFails = true;

        Action capture = () => encoder.CaptureAndSubmit(0, 60);

        capture.Should().Throw<RecordingException>().WithMessage("GStreamer could not allocate a recording buffer.");
        _driver.Live.Should().BeEmpty();
    }

    [Fact]
    public void ARefusedPushLatchesTheFailureAndKeepsTheFrameGstreamerTook()
    {
        LinuxVideoEncoder encoder = Start();
        _media.FrameFlow = -2;

        Action capture = () => encoder.CaptureAndSubmit(0, 60);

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
        LinuxVideoEncoder encoder = Start();
        _media.Post(GstRecordingGraph.ErrorMessage, text);

        Action check = encoder.ThrowIfFailed;

        check.Should().Throw<RecordingException>().WithMessage(message);
        check.Should().Throw<RecordingException>().WithMessage("Linux recording failed.").Which.InnerException!.InnerException!.Message.Should().Be(message);
        _media.Calls.Should().Contain("ReleaseMessage");
    }

    [Fact]
    public void AnEndOfStreamBeforeFinalizationIsAFailure()
    {
        LinuxVideoEncoder encoder = Start();
        _media.Post(GstRecordingGraph.EndMessage);

        Action check = encoder.ThrowIfFailed;

        check.Should().Throw<RecordingException>().WithMessage("The native recording pipeline ended before the requested finalization.");
    }

    [Fact]
    public void ANativeReleaseFailureFailsTheRecording()
    {
        LinuxVideoEncoder encoder = Start();
        encoder.CaptureAndSubmit(0, 60);
        ((LinuxCudaContext.DeviceFrame)_media.Frames[0].Frame).RecordReleaseFailure(new InvalidOperationException("release failed"));

        Action check = encoder.ThrowIfFailed;

        check.Should().Throw<RecordingException>().WithMessage("Linux recording failed.").Which.InnerException!.InnerException!.Message.Should().Be("release failed");
    }

    [Fact]
    public void FinishingEndsTheVideoOnceWaitsForTheMuxerWithoutANativeBoundStopsTheGraphAndFreesTheHeldFrame()
    {
        LinuxVideoEncoder encoder = Start();
        encoder.CaptureAndSubmit(0, 60);
        _media.ReleaseFrames();
        _media.MessagesOnlyWhenWaiting = true;
        _media.Post(GstRecordingGraph.EndMessage);
        _media.Calls.Clear();

        encoder.EndVideo();
        encoder.EndVideo();
        encoder.Audio.End();
        encoder.FinishWriting().Should().BeTrue();

        _media.Calls.Should().ContainInOrder("EndStream compositor-input", "EndStream browser-audio-input", "SetState 1");
        _media.Calls.Count(call => string.Equals(call, "EndStream compositor-input", StringComparison.Ordinal)).Should().Be(1);
        _media.PopTimeouts.Should().Contain(GstRecordingGraph.Unbounded);
        GstRecordingGraph.Unbounded.Should().Be(ulong.MaxValue, "the recording pipeline's thirty-second timeout bounds the wait");
        _media.Released.Should().Contain(["bus", "pipeline:denice-video-recording", "hardware-video-encoder"]);
        _file!.IsClosed.Should().BeTrue();
        _driver.Live.Should().BeEmpty();
        Action capture = () => encoder.CaptureAndSubmit(1, 60);
        capture.Should().Throw<RecordingException>().WithMessage("The Linux recording stream has ended.");
    }

    [Fact]
    public void AMuxerThatStopsWithoutAnEndOfStreamFailsFinalization()
    {
        LinuxVideoEncoder encoder = Start();
        encoder.CaptureAndSubmit(0, 60);
        encoder.EndVideo();

        Action finish = () => encoder.FinishWriting();

        finish.Should().Throw<RecordingException>().WithMessage("The Linux MP4 muxer stopped without an end of stream.");
    }

    [Fact]
    public void AnErrorWhileFinishingFailsWithItsText()
    {
        LinuxVideoEncoder encoder = Start();
        encoder.CaptureAndSubmit(0, 60);
        _media.MessagesOnlyWhenWaiting = true;
        _media.Post(GstRecordingGraph.ErrorMessage, "mp4mux: not negotiated");
        encoder.EndVideo();

        Action finish = () => encoder.FinishWriting();

        finish.Should().Throw<RecordingException>().WithMessage("mp4mux: not negotiated");
    }

    [Fact]
    public void FramesTheEncoderStillHoldsAfterTheMuxerFinishedFailFinalization()
    {
        LinuxVideoEncoder encoder = Start();
        encoder.CaptureAndSubmit(0, 60);
        _media.MessagesOnlyWhenWaiting = true;
        _media.Post(GstRecordingGraph.EndMessage);
        encoder.EndVideo();

        Action finish = () => encoder.FinishWriting();

        finish.Should().Throw<RecordingException>().WithMessage("The Linux encoder has not released all device frames.");
    }

    [Fact]
    public void ACancelledRecordingStopsTheGraphWithoutAnEndOfStream()
    {
        LinuxVideoEncoder encoder = Start();
        _media.Calls.Clear();

        encoder.Cancel();

        _media.Calls.Should().Contain("SetState 1").And.NotContain(call => call.StartsWith("EndStream", StringComparison.Ordinal));
        _media.Released.Should().Contain("pipeline:denice-video-recording");
        _file!.IsClosed.Should().BeTrue();
    }

    [Fact]
    public void AStartUpFailureReleasesEverythingItCreated()
    {
        _media.FailingLinks.Add("video-parser");

        Action start = () => Start();

        start.Should().Throw<NotSupportedException>().WithMessage("The selected hardware elements cannot negotiate the requested recording pipeline.");
        _media.Released.Should().Contain(["bus", "pipeline:denice-video-recording", "hardware-video-encoder"]);
        _driver.ContextsReleased.Should().Be(1);
        _file!.IsClosed.Should().BeTrue();
    }

    [Fact]
    public void AStartUpFailureWhoseCleanupAlsoFailsReportsBothAndRetainsTheGraph()
    {
        // GetState answers ASYNC: READY never completes, and neither does the cleanup's NULL.
        _media.StateResult = 2;

        Action start = () => Start();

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
        _media.RejectedStates.Add(GstRecordingGraph.PlayingState);
        _media.Post(GstRecordingGraph.ErrorMessage, "nvh264enc0: no free encoder session");

        Action start = () => Start();

        start.Should().Throw<InvalidOperationException>().WithMessage("nvh264enc0: no free encoder session");
    }

    [Fact]
    public void AGraphThatCannotPlayWithoutABusErrorSaysSo()
    {
        _media.RejectedStates.Add(GstRecordingGraph.PlayingState);

        Action start = () => Start();

        start.Should().Throw<InvalidOperationException>().WithMessage("The Linux recording pipeline could not start.");
    }

    [Fact]
    public void OneRecordingThroughThePipelineFillsTheGapWithTheRetainedFrameAndFinalizes()
    {
        RecordingPipeline pipeline = RecordingPipeline.Create();
        _ = pipeline.Start(_clock, () => Start(), _ => { });

        pipeline.RecordFrame(0);
        pipeline.RecordFrame(3);
        pipeline.StopIntake();
        _media.Frames.Select(frame => frame.Timestamp).Should().Equal(0UL, 16_666_666UL, 33_333_333UL, 50_000_000UL);
        _media.Frames.Select(frame => frame.Frame).Distinct().Should().HaveCount(2);
        _media.ReleaseFrames();
        _media.MessagesOnlyWhenWaiting = true;
        _media.Post(GstRecordingGraph.EndMessage);
        pipeline.Finish();

        pipeline.RecordingError.Should().BeNull();
        pipeline.EncodedFrames.Should().Be(4);
        _media.Calls.Should().Contain(["EndStream compositor-input", "EndStream browser-audio-input"]);
        _driver.Live.Should().BeEmpty();
        _driver.ContextsReleased.Should().Be(1, "finishing releases the encoder and its CUDA context");
    }

    private LinuxVideoEncoder Start(LinuxOwnedTexture? captured = null)
    {
        LinuxOwnedTexture frame = captured ?? _texture;
        _encoder = LinuxVideoEncoder.Create(_graphics, Destination, 64, 48, () => frame, _media, _driver, path =>
        {
            _files.Add(path);
            _file = new SafeFileHandle(5, ownsHandle: false);
            return _file;
        });
        return _encoder;
    }
}
