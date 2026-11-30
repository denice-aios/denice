// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Linux.Desktop;
using Denice.CrossPlatform.Linux.Recording;
using FluentAssertions;
using Microsoft.Win32.SafeHandles;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The Linux recorder's own logic against GStreamer and CUDA with no hardware: the pipeline it builds, frame checks and
/// increasing timestamps, backpressure (queued ≥ 3, outstanding ≥ 6), error latching, the end-of-stream and state waits
/// (5 s per state, 30 s to finish) and the start-up cleanup aggregate. Not hardware tests: they run on every Linux leg.
/// </summary>
public sealed class LinuxVideoRecorderTests : IDisposable
{
    private const string Destination = "/recordings/linux.mp4";
    private const ulong FrameDuration = 16_666_667;
    private readonly PacingClock _clock = new();
    private readonly FakeEglGraphics _egl = new();
    private readonly FakeCudaDriver _driver = new();
    private readonly FakeGstMedia _media = new();
    private readonly LinuxGpuContext _graphics;
    private readonly LinuxOwnedTexture _texture;
    private readonly List<string> _files = [];
    private SafeFileHandle? _file;
    private LinuxVideoRecorder? _recorder;

    public LinuxVideoRecorderTests()
    {
        _graphics = _egl.Open();
        _texture = LinuxOwnedTexture.Create(_graphics, 64, 48);
    }

    public void Dispose()
    {
        _media.ReleaseFrames();
        _recorder?.Dispose();
        _file?.Dispose();
        _texture.Dispose();
        _graphics.Dispose();
        _egl.Dispose();
        _clock.Dispose();
    }

    [Fact]
    public void StartUpBuildsTheVideoAndAudioPipelineAndPlaysItOnTheSharedContext()
    {
        LinuxVideoRecorder recorder = Start();

        _media.Calls.Should().ContainInOrder(
            "Add hardware-video-encoder",
            "Create appsrc from libgstapp.so as compositor-input",
            "Create h264parse from libgstvideoparsersbad.so as video-parser",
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
            "Link video-parser > recording-muxer",
            "Link recording-muxer > recording-output",
            "Link browser-audio-input > audio-converter",
            "Link audio-parser > recording-muxer",
            "SetState 2",
            "SetState 4");
        _media.StateTimeouts.Should().Equal(LinuxVideoRecorder.StateTimeout);
        LinuxVideoRecorder.StateTimeout.Should().Be(5_000_000_000);
        recorder.HardwareEncoder.Should().Be("nvcudah264enc");
        recorder.OriginTimestamp.Should().Be(_clock.GetTimestamp());
        _files.Should().Equal(Destination);
    }

    [Fact]
    public void AcceptedFramesKeepTheirOriginalTimestamps()
    {
        LinuxVideoRecorder recorder = Start();

        recorder.TryAppend(_texture, 2_000_000_000, FrameDuration).Should().BeTrue();
        recorder.TryAppend(_texture, 2_400_000_000, FrameDuration).Should().BeTrue();

        _media.Frames.Select(frame => (frame.Timestamp, frame.Duration)).Should().Equal((2_000_000_000UL, FrameDuration), (2_400_000_000UL, FrameDuration));
        recorder.SubmittedFrames.Should().Be(2);
    }

    [Theory]
    [InlineData(1_000UL, FrameDuration)]
    [InlineData(999UL, FrameDuration)]
    [InlineData(2_000UL, 0UL)]
    [InlineData(ulong.MaxValue - 5, 10UL)]
    public void FramesMustHaveIncreasingFiniteTimestamps(ulong timestamp, ulong duration)
    {
        LinuxVideoRecorder recorder = Start();
        recorder.TryAppend(_texture, 1_000, FrameDuration).Should().BeTrue();

        Action append = () => recorder.TryAppend(_texture, timestamp, duration);

        append.Should().Throw<ArgumentException>().WithMessage("The recording frame must match its dimensions and preserve increasing finite timestamps.*");
        recorder.SubmittedFrames.Should().Be(1);
    }

    [Fact]
    public void AFrameOfAnotherSizeIsRefused()
    {
        LinuxVideoRecorder recorder = Start();
        using var other = LinuxOwnedTexture.Create(_graphics, 32, 48);

        Action append = () => recorder.TryAppend(other, 0, FrameDuration);

        append.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void AFullInputQueueRefusesTheFrameBeforeCopyingIt()
    {
        LinuxVideoRecorder recorder = Start();
        _media.QueuedVideoBuffers = LinuxVideoRecorder.MaximumQueuedFrames;
        _driver.Calls.Clear();

        recorder.TryAppend(_texture, 0, FrameDuration).Should().BeFalse();

        _driver.Calls.Should().NotContain("Allocate");
        recorder.SubmittedFrames.Should().Be(0);
        _media.QueuedVideoBuffers = LinuxVideoRecorder.MaximumQueuedFrames - 1;
        recorder.TryAppend(_texture, 0, FrameDuration).Should().BeTrue("the refused slot keeps its timestamp for the next frame");
        LinuxVideoRecorder.MaximumQueuedFrames.Should().Be(3);
    }

    [Fact]
    public void SixDeviceFramesStillHeldByTheEncoderRefuseTheNextFrame()
    {
        LinuxVideoRecorder recorder = Start();
        for (ulong frame = 0; frame < LinuxVideoRecorder.MaximumOutstandingFrames; frame++)
        {
            recorder.TryAppend(_texture, frame * FrameDuration, FrameDuration).Should().BeTrue();
        }

        recorder.TryAppend(_texture, 6 * FrameDuration, FrameDuration).Should().BeFalse();

        LinuxVideoRecorder.MaximumOutstandingFrames.Should().Be(6);
        _media.ReleaseFrames();
        recorder.TryAppend(_texture, 7 * FrameDuration, FrameDuration).Should().BeTrue();
    }

    [Fact]
    public void AFrameGstreamerCouldNotTakeIsReleasedByTheRecorder()
    {
        LinuxVideoRecorder recorder = Start();
        _media.FrameBufferFails = true;

        Action append = () => recorder.TryAppend(_texture, 0, FrameDuration);

        append.Should().Throw<InvalidOperationException>().WithMessage("GStreamer could not allocate a recording buffer.");
        _driver.Live.Should().BeEmpty();
    }

    [Fact]
    public void ARefusedPushLatchesTheFailureAndKeepsTheFrameGstreamerTook()
    {
        LinuxVideoRecorder recorder = Start();
        _media.FrameFlow = -2;

        Action append = () => recorder.TryAppend(_texture, 0, FrameDuration);

        Exception first = append.Should().Throw<InvalidOperationException>().WithMessage("GStreamer could not queue a CUDA frame; flow status -2.").Which;
        _media.Frames.Should().ContainSingle().Which.Frame.Should().Match<LinuxCudaContext.DeviceFrame>(frame => frame.IsNativeOwned);
        Action next = () => recorder.TryAppend(_texture, FrameDuration, FrameDuration);
        next.Should().Throw<InvalidOperationException>().WithMessage("Linux recording failed.").WithInnerException<InvalidOperationException>().Which.Should().BeSameAs(first);
        Action finish = recorder.Finish;
        finish.Should().Throw<InvalidOperationException>().WithMessage("Linux recording failed.");
    }

    [Theory]
    [InlineData("nvh264enc0: encode session failed", "nvh264enc0: encode session failed")]
    [InlineData(null, "The native hardware encoding pipeline failed.")]
    public void ABusErrorFailsTheNextFrameAndStaysLatched(string? text, string message)
    {
        LinuxVideoRecorder recorder = Start();
        _media.Post(LinuxVideoRecorder.ErrorMessage, text);

        Action append = () => recorder.TryAppend(_texture, 0, FrameDuration);

        append.Should().Throw<InvalidOperationException>().WithMessage(message);
        Action next = () => recorder.TryAppend(_texture, 0, FrameDuration);
        next.Should().Throw<InvalidOperationException>().WithMessage("Linux recording failed.").WithInnerException<InvalidOperationException>().WithMessage(message);
        _media.Calls.Should().Contain("ReleaseMessage");
    }

    [Fact]
    public void AnEndOfStreamBeforeFinalizationIsAFailure()
    {
        LinuxVideoRecorder recorder = Start();
        _media.Post(LinuxVideoRecorder.EndMessage);

        Action append = () => recorder.TryAppend(_texture, 0, FrameDuration);

        append.Should().Throw<InvalidOperationException>().WithMessage("The native recording pipeline ended before the requested finalization.");
    }

    [Fact]
    public void ANativeReleaseFailureFailsTheRecording()
    {
        LinuxVideoRecorder recorder = Start();
        recorder.TryAppend(_texture, 0, FrameDuration).Should().BeTrue();
        ((LinuxCudaContext.DeviceFrame)_media.Frames[0].Frame).RecordReleaseFailure(new InvalidOperationException("release failed"));

        Action append = () => recorder.TryAppend(_texture, FrameDuration, FrameDuration);

        append.Should().Throw<InvalidOperationException>().WithMessage("Linux recording failed.").WithInnerException<InvalidOperationException>().WithMessage("release failed");
    }

    [Fact]
    public void FinishingEndsBothStreamsWaitsThirtySecondsForTheMuxerAndStopsThePipeline()
    {
        LinuxVideoRecorder recorder = Start();
        recorder.TryAppend(_texture, 0, FrameDuration).Should().BeTrue();
        _media.ReleaseFrames();
        _media.MessagesOnlyWhenWaiting = true;
        _media.Post(LinuxVideoRecorder.EndMessage);
        _media.Calls.Clear();

        recorder.Finish();
        recorder.Finish();

        recorder.Finished.Should().BeTrue();
        _media.Calls.Should().ContainInOrder("EndStream browser-audio-input", "EndStream compositor-input", "SetState 1");
        _media.Calls.Count(call => string.Equals(call, "EndStream compositor-input", StringComparison.Ordinal)).Should().Be(1);
        _media.PopTimeouts.Should().Contain(LinuxVideoRecorder.FinishTimeout);
        LinuxVideoRecorder.FinishTimeout.Should().Be(30_000_000_000);
        _media.Released.Should().Contain(["bus", "pipeline:denice-video-recording", "hardware-video-encoder"]);
        _file!.IsClosed.Should().BeTrue();
        Action append = () => recorder.TryAppend(_texture, FrameDuration, FrameDuration);
        append.Should().Throw<InvalidOperationException>().WithMessage("The Linux recording stream has ended.");
    }

    [Fact]
    public void ARecordingWithoutVideoFramesCannotBeFinalized()
    {
        LinuxVideoRecorder recorder = Start();

        Action finish = recorder.Finish;

        finish.Should().Throw<InvalidOperationException>().WithMessage("Cannot finalize a Linux recording without video frames.");
        _media.Calls.Should().NotContain(call => call.StartsWith("EndStream", StringComparison.Ordinal));
    }

    [Fact]
    public void AMuxerThatDoesNotFinishInThirtySecondsTimesOut()
    {
        LinuxVideoRecorder recorder = Start();
        recorder.TryAppend(_texture, 0, FrameDuration).Should().BeTrue();

        Action finish = recorder.Finish;

        finish.Should().Throw<TimeoutException>().WithMessage("The Linux MP4 muxer did not finish within 30 seconds.");
        recorder.Finished.Should().BeFalse();
    }

    [Fact]
    public void AnErrorWhileFinishingFailsWithItsText()
    {
        LinuxVideoRecorder recorder = Start();
        recorder.TryAppend(_texture, 0, FrameDuration).Should().BeTrue();
        _media.MessagesOnlyWhenWaiting = true;
        _media.Post(LinuxVideoRecorder.ErrorMessage, "mp4mux: not negotiated");

        Action finish = recorder.Finish;

        finish.Should().Throw<InvalidOperationException>().WithMessage("mp4mux: not negotiated");
        recorder.Finished.Should().BeFalse();
    }

    [Fact]
    public void FramesTheEncoderStillHoldsAfterTheMuxerFinishedFailFinalization()
    {
        LinuxVideoRecorder recorder = Start();
        recorder.TryAppend(_texture, 0, FrameDuration).Should().BeTrue();
        _media.MessagesOnlyWhenWaiting = true;
        _media.Post(LinuxVideoRecorder.EndMessage);

        Action finish = recorder.Finish;

        finish.Should().Throw<InvalidOperationException>().WithMessage("The Linux encoder has not released all device frames.");
        recorder.Finished.Should().BeFalse();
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
    public void AStartUpFailureWhoseCleanupAlsoFailsReportsBothAndRetainsThePipeline()
    {
        // GetState answers ASYNC: READY never completes, and neither does the cleanup's NULL.
        _media.StateResult = 2;

        Action start = () => Start();

        AggregateException failure = start.Should().Throw<AggregateException>().Which;
        failure.Message.Should().StartWith("Linux encoder startup and native cleanup failed; resources remain retained.");
        failure.InnerExceptions.Should().HaveCount(2).And.AllSatisfy(inner => inner.Message.Should().Be("The Linux media pipeline did not complete its requested state transition."));
        _media.StateTimeouts.Should().AllBeEquivalentTo(LinuxVideoRecorder.StateTimeout);
        _media.Released.Should().NotContain("pipeline:denice-video-recording");
        _driver.ContextsReleased.Should().Be(0);
    }

    [Fact]
    public void APipelineThatCannotPlayReportsTheBusError()
    {
        _media.RejectedStates.Add(LinuxVideoRecorder.PlayingState);
        _media.Post(LinuxVideoRecorder.ErrorMessage, "nvh264enc0: no free encoder session");

        Action start = () => Start();

        start.Should().Throw<InvalidOperationException>().WithMessage("nvh264enc0: no free encoder session");
    }

    [Fact]
    public void APipelineThatCannotPlayWithoutABusErrorSaysSo()
    {
        _media.RejectedStates.Add(LinuxVideoRecorder.PlayingState);

        Action start = () => Start();

        start.Should().Throw<InvalidOperationException>().WithMessage("The Linux recording pipeline could not start.");
    }

    private LinuxVideoRecorder Start()
    {
        _recorder = LinuxVideoRecorder.Create(_graphics, Destination, 64, 48, _clock, _media, _driver, path =>
        {
            _files.Add(path);
            _file = new SafeFileHandle(5, ownsHandle: false);
            return _file;
        });
        return _recorder;
    }
}
