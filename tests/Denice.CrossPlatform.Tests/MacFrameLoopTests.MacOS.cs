// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.CrossPlatform.Browser;
using Denice.CrossPlatform.Failures;
using Denice.CrossPlatform.MacOS.Desktop;
using Denice.CrossPlatform.MacOS.Hardware.Recording;
using Denice.CrossPlatform.MacOS.Recording;
using Denice.Desktop.Browser;
using Denice.Desktop.Frames;
using Denice.Desktop.Recording;
using FluentAssertions;
using Xilium.CefGlue;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The macOS desktop's frame loop against fakes, off the main thread: 60 Hz frame gating, the ten-second browser close,
/// graphics failures captured in a Chromium callback and rethrown, the frames' route into the shared recording pipeline,
/// Cocoa event dispatch, and the frame statistics. Not hardware tests: they run on every Mac leg.
/// </summary>
public sealed class MacFrameLoopTests : IDisposable
{
    private static readonly Func<string, int, int, Action<IPixelBuffer>, IVideoEncoder> NoRecorder =
        (_, _, _, _) => throw new InvalidOperationException("No recording was requested.");

    private readonly PacingClock _clock = new();
    private readonly FakeMetalWindow _gpu = new();
    private readonly FakeCocoaEventLoop _cocoa = new();
    private readonly DesktopBrowserScript _browser = new();
    private readonly FakeVideoWriter _writer = new();
    private readonly FakeAudioInput _audio = new();
    private readonly RecordingPipeline _recording = RecordingPipeline.Create();
    private readonly FrameStatistics _statistics = FrameStatistics.Create();
    private readonly MacGpuWindow _window;
    private readonly MacFrameLoop _loop;

    public MacFrameLoopTests()
    {
        _window = MacGpuWindow.Create(_gpu);
        _loop = MacFrameLoop.Create(_browser.Browser(), _cocoa, _recording, _statistics, _clock);
    }

    public void Dispose()
    {
        _loop.CloseWindow();
        _window.Dispose();
        _gpu.Dispose();
        _audio.Dispose();
        _writer.Dispose();
        _writer.Release();
        _clock.Dispose();
    }

    [Fact]
    public void AFrameIsRenderedOncePerSixtyHertzSlot()
    {
        _loop.Open(() => _window, recordingPath: null, NoRecorder);
        _gpu.PresentedSizes.Should().HaveCount(1, "opening renders the first frame");

        _loop.RenderFrame();
        _clock.Advance(TimeSpan.FromMilliseconds(16));
        _loop.RenderFrame();
        _gpu.PresentedSizes.Should().HaveCount(1, "the first 60 Hz slot lasts 16.7 ms");

        _clock.Advance(TimeSpan.FromMilliseconds(1));
        _loop.RenderFrame();
        _clock.Advance(TimeSpan.FromMilliseconds(100));
        _loop.RenderFrame();

        _gpu.PresentedSizes.Should().HaveCount(3, "a late frame renders once, skipping the missed slots");
        _gpu.OrbTimes.Should().Equal(0, 0.017, 0.117);
        _statistics.Frames.Should().Be(3);
    }

    [Fact]
    public void TheLoopRunsAtSixtyFramesPerSecondUntilTheWindowCloses()
    {
        long started = _clock.GetTimestamp();
        _gpu.VisibleWhen = () => _clock.GetElapsedTime(started) < TimeSpan.FromSeconds(1);
        _loop.Open(() => _window, recordingPath: null, NoRecorder);

        _loop.Run(Follower(), durationSeconds: null);

        _statistics.Frames.Should().Be(60);
        _cocoa.Pumps.Should().Be(1000, "Cocoa is pumped every millisecond");
        _browser.Pumps.Should().Be(1000);
        _cocoa.OpenPools.Should().Be(0, "every frame's autorelease pool is released");
    }

    [Fact]
    public void TheLoopEndsWhenTheBrowserCloses()
    {
        _loop.Open(() => _window, recordingPath: null, NoRecorder);
        _browser.ClosesAfterPumps = 3;
        _browser.Browser().RequestClose();

        _loop.Run(Follower(), durationSeconds: null);

        _browser.Pumps.Should().Be(3);
    }

    [Fact]
    public void CocoaEventsGoToTheWindowThenToTheApplication()
    {
        _gpu.AddEvent(7, new FakeCocoaEvent(1, 100, 668));
        _gpu.AddEvent(8, new FakeCocoaEvent(5, 100, 668, Own: false));
        _loop.Open(() => _window, recordingPath: null, NoRecorder);
        _cocoa.Queue(7, 8);
        _browser.ClosesAfterPumps = 1;
        _browser.Browser().RequestClose();

        _loop.Run(Follower(), durationSeconds: null);

        _browser.Input.Should().Equal("click 100,100 button 0 down x1");
        _cocoa.Sent.Should().Equal(7, 8);
    }

    [Fact]
    public void ABrowserThatClosesWithinTenSecondsIsPumpedUntilClosed()
    {
        _loop.Open(() => _window, recordingPath: null, NoRecorder);
        _browser.ClosesAfterPumps = 5;

        _loop.CloseBrowser();

        _browser.CloseRequested.Should().BeTrue();
        _browser.IsClosed.Should().BeTrue();
        _cocoa.Pumps.Should().Be(5);
        _loop.CloseBrowser();
        _browser.Pumps.Should().Be(5, "an already closed browser is not pumped again");
    }

    [Fact]
    public void ABrowserThatDoesNotCloseWithinTenSecondsFails()
    {
        _loop.Open(() => _window, recordingPath: null, NoRecorder);
        long started = _clock.GetTimestamp();

        Action close = _loop.CloseBrowser;

        close.Should().Throw<IOException>().WithMessage("Chromium did not close within ten seconds.");
        _clock.GetElapsedTime(started).Should().Be(TimeSpan.FromSeconds(10));
        _browser.Pumps.Should().Be(10_000);
    }

    [Fact]
    public void AnAcceleratedFrameWithoutAnIOSurfaceIsCapturedAndRethrownByTheLoop()
    {
        _loop.Open(() => _window, recordingPath: null, NoRecorder);

        _loop.OnAcceleratedFrame(default, (int)CefColorType.Bgra8888, 10, 10, 0, 0, 0, 0, popup: false);
        Action run = () => _loop.Run(Follower(), durationSeconds: null);

        run.Should().Throw<CallbackFailedException>().WithMessage("The native BrowserFrame callback failed: *borrowed IOSurface*")
            .WithInnerException<BrowserFrameException>().WithMessage("*borrowed IOSurface*");
    }

    [Fact]
    public void ANativePixmapFrameIsRejected()
    {
        _loop.Open(() => _window, recordingPath: null, NoRecorder);
        BrowserGpuPlane[] planes = [new BrowserGpuPlane(3, 0, 64, 4096)];

        _loop.OnAcceleratedFrame(new BrowserGpuBuffer(planes, 0), (int)CefColorType.Bgra8888, 10, 10, 0, 0, 0, 0, popup: false);
        Action run = () => _loop.Run(Follower(), durationSeconds: null);

        run.Should().Throw<CallbackFailedException>().WithInnerException<BrowserFrameException>();
    }

    [Fact]
    public void ACompositorFailureInsideTheCallbackIsRethrownWithItsCause()
    {
        _loop.Open(() => _window, recordingPath: null, NoRecorder);

        _loop.OnAcceleratedFrame(new BrowserGpuBuffer(FakeSurfaces.Page), 99, 10, 10, 0, 0, 0, 0, popup: false);
        Action run = () => _loop.Run(Follower(), durationSeconds: null);

        run.Should().Throw<CallbackFailedException>().WithInnerException<BrowserFrameException>().WithMessage("*color format 99*");
    }

    [Fact]
    public void AcceleratedFramesAndPopupsReachTheWindow()
    {
        _loop.Open(() => _window, recordingPath: null, NoRecorder);

        _loop.OnPopup(true, 1, 2, 30, 40);
        _loop.OnAcceleratedFrame(new BrowserGpuBuffer(FakeSurfaces.Popup), (int)CefColorType.Bgra8888, 30, 40, 0, 0, 0, 0, popup: true);
        _loop.OnAcceleratedFrame(new BrowserGpuBuffer(FakeSurfaces.Page), (int)CefColorType.Bgra8888, 1024, 768, 0, 0, 0, 0, popup: false);

        _gpu.SharedReads.Select(read => read.Surface).Should().Equal(FakeSurfaces.Popup, FakeSurfaces.Page);
    }

    [Fact]
    public void EachRenderedFrameIsCopiedIntoTheEncoderAtItsSlot()
    {
        _loop.Open(() => _window, "out.mp4", Recorders);
        _clock.Advance(TimeSpan.FromMilliseconds(50));
        _loop.RenderFrame();
        _loop.StopRecording();
        _loop.FinishRecording();

        _writer.Appended.Should().Equal(0, 1, 2, 3);
        _gpu.SharedWrites.Should().HaveCount(2, "each captured frame is copied once; held frames reuse the previous copy");
        _statistics.Describe(null).Should().StartWith("Rendered 2 frames. Recorder accepted 2 newly captured frames and encoded 4 frames including holds.")
            .And.EndWith("Browser audio: no failures.");
        _writer.LiveReferences.Should().Be(0, "every pixel buffer reference is released");
        _recording.RecordingError.Should().BeNull();
    }

    [Fact]
    public void ARecorderFailureAfterTheFirstFrameBecomesTheRecordingErrorAndTheRunContinues()
    {
        _loop.Open(() => _window, "out.mp4", Recorders);
        _writer.AppendResult = false;
        _clock.Advance(TimeSpan.FromMilliseconds(20));

        _loop.RenderFrame();
        _clock.Advance(TimeSpan.FromMilliseconds(20));
        _loop.RenderFrame();

        _recording.RecordingError.Should().StartWith("Cannot append recording frame: fake encoder error");
        _gpu.Titles.Should().Equal(["DENICE — Recording failed: " + _recording.RecordingError], "the error is shown once, when it is first kept");
        _writer.Appended.Should().Equal([0L, 1L], "no frame is submitted after the recording failed");
        _statistics.Frames.Should().Be(3);
    }

    [Fact]
    public void ARecorderFailureBeforeAnyFrameIsARecordingStartFailure()
    {
        _writer.AppendResult = false;

        Action open = () => _loop.Open(() => _window, "out.mp4", Recorders);

        open.Should().Throw<RecordingException>().WithMessage("Cannot append recording frame: *");
        _recording.RecordingError.Should().BeNull();
    }

    [Fact]
    public void ARecordingThatAcceptedNoFrameCannotStop()
    {
        _writer.QueuePoolStatuses(MacVideoEncoder.AllocationThresholdExceeded);
        _loop.Open(() => _window, "out.mp4", Recorders);

        Action stop = _loop.StopRecording;

        stop.Should().Throw<RecordingException>().WithMessage(RecordingPipeline.NoVideoFrames);
        _writer.Cancelled.Should().BeTrue("an empty recording is cancelled");
    }

    [Fact]
    public void AFinalizationFailureBecomesTheRecordingErrorAndTheStatisticsKeepTheCounts()
    {
        _writer.FinishResult = false;
        _loop.Open(() => _window, "out.mp4", Recorders);

        _loop.FinishRecording();

        _recording.RecordingError.Should().StartWith("Cannot finalize recording; recoverable fragments remain at out.mp4: fake encoder error");
        _statistics.CapturedVideoFrames.Should().Be(1);
        _statistics.EncodedVideoFrames.Should().Be(1);
    }

    [Fact]
    public void StatisticsReportMeansPerFrameAndTheAudioFailure()
    {
        FrameStatistics statistics = FrameStatistics.Create();
        statistics.Describe("boom").Should().Be("Rendered 0 frames. Recorder accepted 0 newly captured frames and encoded 0 frames including holds. Mean GPU render: 0.00 ms; recording capture: 0.00 ms; held-frame submission: 0.00 ms. Browser audio: FAILED: boom");

        statistics.Frames = 4;
        statistics.RenderMilliseconds = 10;
        statistics.CaptureMilliseconds = 2;
        statistics.HeldMilliseconds = 1;
        statistics.Describe(null).Should().Contain("Mean GPU render: 2.50 ms; recording capture: 0.50 ms; held-frame submission: 0.25 ms.");
    }

    private IVideoEncoder Recorders(string path, int width, int height, Action<IPixelBuffer> capture) =>
        MacVideoEncoder.Create(path, width, height, capture, (_, _, _) => _writer, _ => _audio);

    private ApplicationPageFollower Follower()
    {
        var script = new RecoveryScript();
        return new ApplicationPageFollower(script.Session(), _browser.Browser(), _clock);
    }
}
