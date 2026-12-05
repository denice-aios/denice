// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.CrossPlatform.Failures;
using Denice.Desktop;
using Denice.Desktop.Browser;
using Denice.Desktop.Frames;
using Denice.Desktop.Recording;
using Denice.Engine;
using Denice.TestHelpers;
using FluentAssertions;
using SkiaSharp;
using Xilium.CefGlue;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The one desktop run loop and its frames against a fake OS host and window, off the main thread, on every OS: start and
/// stop order, 60 Hz frame gating, the ten-second browser close, retention after a browser that did not close, graphics
/// failures captured in Chromium's callbacks and rethrown, the layout the window draws, the frames' route into the shared
/// recording pipeline, the exit code, and the one statistics sentence.
/// </summary>
public sealed class DesktopRunTests : IDisposable
{
    private const string Recording = "out.mp4";
    private const nint PageTexture = 0x1000;
    private const nint PopupTexture = 0x2000;
    private static readonly Uri StartupPage = new("data:text/html,startup");
    private readonly PacingClock _clock = new();
    private readonly FakeDesktopHost _host = new();
    private readonly IPlatformDesktop _desktop;
    private readonly IApplicationSession _session = FixedApplicationSession.Create(StartupPage);
    private readonly List<string> _startupLines = [];
    private readonly IStartupTimeline _startup;

    public DesktopRunTests()
    {
        _desktop = DesktopRun.Create(_host, InlineFrameRunner.Create);
        _startup = StartupTimeline.Create(_clock, _clock.GetTimestamp(), _startupLines.Add);
        _host.Script.ClosesAfterPumps = 1;
    }

    private IPlatformBrowserFrameSink Frames => (IPlatformBrowserFrameSink)_desktop;

    public void Dispose()
    {
        _host.Encoder.Release();
        _clock.Dispose();
    }

    [Fact]
    public void ARunStartsAndStopsInTheDesignedOrder()
    {
        CloseWindowAfter(TimeSpan.FromMilliseconds(50));

        int exit = Run(Recording);

        exit.Should().Be(0);
        _host.Events.Where(entry => !string.Equals(entry, "present", StringComparison.Ordinal)).Should().Equal(
            "window open 1024x768",
            "encoder out.mp4",
            "audio start",
            "speech start",
            "browser start " + _session.StartupPage,
            "browser close",
            "browser shutdown",
            "speech stop",
            "audio release",
            "window dispose");
        _host.Events.IndexOf("present").Should().Be(2, "the first frame is rendered once the encoder exists, before the mixer starts");
        _session.Stopped.IsCompleted.Should().BeTrue("the session stops before the browser closes");
        _host.Encoder.Calls.Should().Contain("end video");
        _desktop.LastRecordingError.Should().BeNull();
        _startupLines.Should().HaveCount(2, "the start writes main and the first presented frame once each, and is not ready");
        _startupLines[1].Should().StartWith("startup event=first-frame ms=");
    }

    [Fact]
    public void AFrameIsRenderedOncePerSixtyHertzSlot()
    {
        FrameStatistics statistics = FrameStatistics.Create();
        using DesktopFrames frames = DesktopFrames.Create(_host.Window, RecordingPipeline.Create(), statistics, _startup, _clock, Show());

        frames.Start(encoders: null);
        _host.Window.Presented.Should().HaveCount(1, "starting renders the first frame");
        frames.Render();
        _clock.Advance(TimeSpan.FromMilliseconds(16));
        frames.Render();
        _host.Window.Presented.Should().HaveCount(1, "the first 60 Hz slot lasts 16.7 ms");

        _clock.Advance(TimeSpan.FromMilliseconds(1));
        frames.Render();
        _clock.Advance(TimeSpan.FromMilliseconds(100));
        frames.Render();

        _host.Window.Presented.Select(frame => frame.Seconds).Should().Equal(0, 0.017, 0.117);
        statistics.Frames.Should().Be(3, "a late frame renders once, skipping the missed slots");
    }

    [Fact]
    public void TheLoopRunsAtSixtyFramesPerSecondUntilTheWindowCloses()
    {
        CloseWindowAfter(TimeSpan.FromSeconds(1));

        _ = Run(recordingPath: null);

        _desktop.LastFrameStatistics.Should().StartWith("Renderer: fake renderer. Rendered 60 frames; imported 0 browser frames.");
        _host.Window.Pumps.Should().Be(1001, "the window's events are pumped every millisecond, and once more while the browser closes");
        _host.Script.Pumps.Should().Be(1001);
        _host.Window.OpenScopes.Should().Be(0, "every iteration's scope is closed");
        _host.Window.Iterations.Should().Be(1001);
    }

    [Fact]
    public void TheLoopEndsWhenTheBrowserCloses()
    {
        _host.Script.ClosesAfterPumps = 3;
        _host.Window.OnPump = browser =>
        {
            if (!_host.Script.CloseRequested)
            {
                browser.RequestClose();
            }
        };

        int exit = Run(recordingPath: null);

        exit.Should().Be(0);
        _host.Script.Pumps.Should().Be(3);
        _host.Events.Count(entry => string.Equals(entry, "browser close", StringComparison.Ordinal)).Should().Be(1, "a closed browser is not asked to close again");
        _host.Window.Disposals.Should().Be(1);
    }

    [Fact]
    public void ABrowserThatDoesNotCloseWithinTenSecondsFailsAndKeepsTheWindowAndMixer()
    {
        _host.Script.ClosesAfterPumps = null;
        CloseWindowAfter(TimeSpan.FromMilliseconds(10));

        Action run = () => Run(recordingPath: null);

        run.Should().Throw<IOException>().WithMessage("Chromium did not close within ten seconds*");
        _host.Events.Should().NotContain(["browser shutdown", "speech stop", "audio release", "window dispose"], "native callbacks may still reach them");
        _host.Window.Disposals.Should().Be(0);
        Action again = () => Run(recordingPath: null);
        again.Should().Throw<InvalidOperationException>().WithMessage("A prior desktop run has not finished shutdown*");
    }

    [Fact]
    public void AWindowThatCannotOpenEndsTheRunBeforeTheMixerAndBrowserStart()
    {
        _host.OpenFailure = new InvalidOperationException("no GPU");

        Action run = () => Run(Recording);

        run.Should().Throw<InvalidOperationException>().WithMessage("no GPU");
        _host.Events.Should().Equal("window open 1024x768", "speech stop", "audio release");
        _desktop.LastFrameStatistics.Should().StartWith("Renderer: none. Rendered 0 frames;");
        _startupLines.Should().HaveCount(2, "a run that cannot open its window fails before any frame");
        _startupLines[1].Should().StartWith("startup event=failed ms=");
    }

    [Fact]
    public void ARecordingThatCannotStartEndsTheRunBeforeTheMixerAndBrowserStart()
    {
        _host.Encoder.CaptureFailure = new RecordingException("encoder refused the frame");

        Action run = () => Run(Recording);

        run.Should().Throw<RecordingException>().WithMessage("*encoder refused the frame*");
        _host.Events.Should().NotContain(["audio start", "speech start"]);
        _host.Events.Should().NotContain(entry => entry.StartsWith("browser start", StringComparison.Ordinal));
        _host.Events.Should().EndWith(["audio release", "window dispose"]);
        _desktop.LastRecordingError.Should().Be(RecordingPipeline.NoVideoFrames, "the pipeline cancels a recording that accepted no frame and keeps that as the recording error");
    }

    [Fact]
    public void AWindowWhoseReleaseFailedEndsTheRunWithExitCodeOne()
    {
        _host.Window.ReleaseFailed = true;
        CloseWindowAfter(TimeSpan.FromMilliseconds(5));

        Run(recordingPath: null).Should().Be(1);
    }

    [Fact]
    public void AnAcceleratedFrameOutsideItsTextureIsRecordedAndRethrownByTheLoop()
    {
        _host.Window.OnPump = _ => Frames.OnAcceleratedFrame(new BrowserGpuBuffer(PageTexture), (int)CefColorType.Bgra8888, 100, 100, 50, 0, 60, 100, popup: false);

        Action run = () => Run(recordingPath: null);

        run.Should().Throw<CallbackFailedException>().WithMessage("The native BrowserFrame callback failed: *visible rectangle*")
            .WithInnerException<BrowserFrameException>();
        _host.Window.Imports.Should().BeEmpty("a checked condition is recorded without reaching the window");
    }

    [Fact]
    public void AWindowImportFailureInsideTheCallbackIsRethrownWithItsCause()
    {
        _host.Window.ImportFailure = new BrowserFrameException("Unsupported Chromium GPU color format 99.");
        _host.Window.OnPump = _ => Frames.OnAcceleratedFrame(new BrowserGpuBuffer(PageTexture), 99, 10, 10, 0, 0, 0, 0, popup: false);

        Action run = () => Run(recordingPath: null);

        run.Should().Throw<CallbackFailedException>().WithInnerException<BrowserFrameException>().WithMessage("*color format 99*");
    }

    [Fact]
    public void AFrameBeforeTheWindowExistsIsRecordedAsUnavailable()
    {
        Frames.OnAcceleratedFrame(new BrowserGpuBuffer(PageTexture), (int)CefColorType.Bgra8888, 10, 10, 0, 0, 0, 0, popup: false);
        CloseWindowAfter(TimeSpan.FromMilliseconds(5));

        Action run = () => Run(recordingPath: null);

        run.Should().NotThrow("a new run resets the graphics failures of the last");
    }

    [Theory]
    [InlineData(100, 100, 0, 0, 0, 0, true, 0, 0, 100, 100)]
    [InlineData(100, 100, 10, 20, 50, 40, true, 10, 20, 50, 40)]
    [InlineData(100, 100, 60, 0, 50, 100, false, 0, 0, 0, 0)]
    [InlineData(100, 100, -1, 0, 10, 10, false, 0, 0, 0, 0)]
    [InlineData(0, 100, 0, 0, 0, 0, false, 0, 0, 0, 0)]
    public void TheVisibleRectangleIsTheWholeFrameUnlessGivenAndMustLieInsideIt(int width, int height, int x, int y, int visibleWidth, int visibleHeight, bool valid, float left, float top, float expectedWidth, float expectedHeight)
    {
        bool accepted = DesktopFrames.TryVisible(width, height, x, y, visibleWidth, visibleHeight, out SKRect visible);

        accepted.Should().Be(valid);
        if (valid)
        {
            visible.Should().Be(SKRect.Create(left, top, expectedWidth, expectedHeight));
        }
    }

    [Fact]
    public void ImportedLayersAndAShownPopupReachTheLayout()
    {
        using DesktopFrames frames = DesktopFrames.Create(_host.Window, RecordingPipeline.Create(), FrameStatistics.Create(), _startup, _clock, Show());
        frames.Start(encoders: null);
        frames.HasPage.Should().BeFalse();

        frames.Popup(true, 1, 2, 30, 40);
        frames.Import(BrowserLayer.Popup, new BrowserGpuBuffer(PopupTexture), (int)CefColorType.Bgra8888, 30, 40, SKRect.Create(30, 40));
        frames.Import(BrowserLayer.Page, new BrowserGpuBuffer(PageTexture), (int)CefColorType.Rgba8888, 1024, 768, SKRect.Create(512, 384));
        frames.Present(0.5);
        frames.Popup(false, 1, 2, 30, 40);
        frames.Present(0.6);

        frames.HasPage.Should().BeTrue();
        _host.Window.Imports.Should().Equal(
            new FakeDesktopWindow.Import(BrowserLayer.Popup, PopupTexture, (int)CefColorType.Bgra8888, 30, 40),
            new FakeDesktopWindow.Import(BrowserLayer.Page, PageTexture, (int)CefColorType.Rgba8888, 1024, 768));
        FakeDesktopWindow.Presentation shown = _host.Window.Presented[^2];
        shown.PageSource.Should().Be(SKRect.Create(512, 384));
        shown.PopupSource.Should().Be(SKRect.Create(30, 40));
        shown.PopupDestination.Should().Be(SKRect.Create(1, 2, 30, 40));
        _host.Window.Presented[^1].PopupSource.Should().BeNull("a hidden popup is not drawn");
        _host.Window.Presented[0].PageSource.Should().BeNull("no page frame had arrived");
    }

    [Theory]
    [InlineData(1920, 1080, 1920, 1080)]
    [InlineData(2048, 1536, 1024, 768)]
    [InlineData(1200, 900, 800, 600)]
    public void TheSceneIsTheWindowsPointsOverItsWholeDrawable(int pixelWidth, int pixelHeight, int pointWidth, int pointHeight)
    {
        _host.Window.PixelSize = new SKSizeI(pixelWidth, pixelHeight);
        _host.Window.PointSize = new SKSizeI(pointWidth, pointHeight);
        using DesktopFrames frames = DesktopFrames.Create(_host.Window, RecordingPipeline.Create(), FrameStatistics.Create(), _startup, _clock, Show());

        frames.Start(encoders: null);

        FakeDesktopWindow.Presentation presented = _host.Window.Presented.Single();
        presented.SceneSize.Should().Be(new SKSizeI(pointWidth, pointHeight), "one CSS pixel of the page is one window point");
        presented.SceneDestination.Should().Be(SKRect.Create(pixelWidth, pixelHeight), "nothing is letterboxed: the scene is the window");
        presented.OrbSlot.Should().Be(LayoutNumbers.Screen.NoneOrbSlot(new SKSizeI(pointWidth, pointHeight)), "before the page reports its slot, the orb is drawn from the first frame where the startup page will report it");
        presented.OrbSlot.Should().NotBeNull();
    }

    [Fact]
    public void ThePageStartsAtTheWindowsPointsFollowsItsResizesAndPlacesTheOrb()
    {
        var slot = SKRect.Create(374, 246, 276, 276);
        _host.Window.PointSize = new SKSizeI(1280, 800);
        _host.Window.OnPump = _ =>
        {
            if (_host.Window.Pumps == 2)
            {
                _host.Window.PointSize = new SKSizeI(900, 700);
                _host.Script.OrbSlot = slot;
            }

            if (_host.Window.Pumps == 3)
            {
                _host.Window.PointSize = SKSizeI.Empty;
            }
        };
        CloseWindowAfter(TimeSpan.FromMilliseconds(100));

        _ = Run(null);

        _host.Script.StartViewport.Should().Be(new SKSizeI(1280, 800));
        _host.Script.Viewports.Should().Equal([new SKSizeI(900, 700)], "the browser follows a resize once, and never to an empty window");
        _host.Window.Presented[^1].OrbSlot.Should().Be(slot);
        _host.Script.BeginFrames.Should().BePositive("each rendered tick asks the browser for its next frame");
        _host.Script.BeginFrames.Should().BeLessThan(_host.Window.Presented.Count, "the first frame is rendered before the browser starts, and no frame is asked for outside a tick");
    }

    [Fact]
    public void AWindowWithNoVisibleAreaRendersNothingAndKeepsItsSlot()
    {
        _host.Window.PixelSize = SKSizeI.Empty;
        using DesktopFrames frames = DesktopFrames.Create(_host.Window, RecordingPipeline.Create(), FrameStatistics.Create(), _startup, _clock, Show());
        frames.Start(encoders: null);
        _host.Window.Presented.Should().BeEmpty();

        // The window's size reaches the frames from the main thread (DesktopFrames.FollowWindow), never from the window.
        frames.FollowWindow(new SKSizeI(800, 600), new SKSizeI(800, 600));
        frames.Render();

        _host.Window.Presented.Single().Seconds.Should().Be(0, "the slot was not taken while the window had no area");
    }

    [Fact]
    public void TheOrbsSpriteIsDrawnOnTheWindowsGpuAndReleasedWithTheFrames()
    {
        DesktopFrames frames = DesktopFrames.Create(_host.Window, RecordingPipeline.Create(), FrameStatistics.Create(), _startup, _clock, Show());

        frames.Dispose();

        _host.Window.CreatedSurfaces.Should().Equal(new SKSizeI(8, 8));
    }

    [Fact]
    public void EachRenderedFrameIsSubmittedToTheEncoderAtItsSlotAndTheStatisticsKeepTheCounts()
    {
        CloseWindowAfter(TimeSpan.FromMilliseconds(50));

        _ = Run(Recording);

        _host.EncoderSize.Should().Be(new SKSizeI(1024, 768));
        _host.Encoder.Captured.Should().Equal(0, 1, 2);
        _desktop.LastFrameStatistics.Should().Contain("Rendered 3 frames; imported 0 browser frames. Recorder accepted 3 newly captured frames and encoded 3 frames including holds at 1024x768; dropped 0 while the encoder was busy.")
            .And.Contain("Browser audio: no failures. Each second (browser frames asked/imported; frames rendered/captured/dropped; audio arrived/silence marked): 0s ")
            .And.EndWith(" 3/3/0 0ms/0ms.", "the run's three frames all fall in its first second, each captured, and no browser audio or silence mark arrives");
    }

    [Fact]
    public void TheRecordingIsAtTheWindowsEvenPixelSize()
    {
        _host.Window.PixelSize = new SKSizeI(1023, 767);
        CloseWindowAfter(TimeSpan.FromMilliseconds(5));

        _ = Run(Recording);

        _host.EncoderSize.Should().Be(new SKSizeI(1024, 768));
    }

    [Fact]
    public void ARecordingFailureAfterTheFirstFrameIsShownInTheTitleAndTheRunContinues()
    {
        _host.Window.OnPump = _ =>
        {
            if (_host.Encoder.Captured.Count > 0)
            {
                _host.Encoder.CaptureFailure = new RecordingException("fake encoder error");
            }
        };
        CloseWindowAfter(TimeSpan.FromMilliseconds(50));

        int exit = Run(Recording);

        exit.Should().Be(0);
        _desktop.LastRecordingError.Should().StartWith("fake encoder error");
        _host.Window.Titles.Should().Equal([RecordingPipeline.FailedTitle + _desktop.LastRecordingError], "the error is shown once, when it is first kept");
        _desktop.LastFrameStatistics.Should().Contain("Rendered 3 frames");
    }

    [Fact]
    public void TheFirstBrowserAudioFailureIsKeptWithoutARecordingAndReportedInTheStatistics()
    {
        var sink = (IPlatformBrowserAudioSink)_desktop;
        _desktop.LastFrameStatistics.Should().EndWith("Browser audio: no failures.");

        sink.OnAudioStarted(2, 48_000);
        sink.OnAudioPacket(new float[240 * 2], 240, 5);
        sink.OnAudioStopped();
        sink.OnAudioError("The output device was lost.");
        sink.OnAudioError("a later failure");

        _desktop.LastAudioError.Should().Be("The output device was lost.");
        _desktop.LastRecordingError.Should().BeNull();
        _desktop.LastFrameStatistics.Should().EndWith("Browser audio: FAILED: The output device was lost.");
    }

    [Fact]
    public void StatisticsReportMeansPerFrameAndTheAudioFailure()
    {
        FrameStatistics statistics = FrameStatistics.Create();
        statistics.Describe("boom").Should().Be("Renderer: none. Rendered 0 frames; imported 0 browser frames. Recorder accepted 0 newly captured frames and encoded 0 frames including holds at 0x0; dropped 0 while the encoder was busy. Mean GPU render: 0.00 ms; recording capture: 0.00 ms; held-frame submission: 0.00 ms. Browser audio: FAILED: boom");

        statistics.Frames = 4;
        statistics.RenderMilliseconds = 10;
        statistics.CaptureMilliseconds = 2;
        statistics.HeldMilliseconds = 1;
        statistics.Describe(null).Should().Contain("Mean GPU render: 2.50 ms; recording capture: 0.50 ms; held-frame submission: 0.25 ms.");
        statistics.Reset();
        statistics.Describe(null).Should().StartWith("Renderer: none. Rendered 0 frames;");
    }

    [Fact]
    public void StatisticsReportTheBootShowsReadyAndJitterOnTheFrameClockUntilReset()
    {
        FrameStatistics statistics = FrameStatistics.Create();
        statistics.Describe(null).Should().NotContain("Boot show", "ready has not reached the show");

        statistics.ShowReady(2.6704, 2.8833);
        statistics.AudioArrivedAt(TimeSpan.FromSeconds(0.5), 4800);
        statistics.Describe(null).Should().Contain("Browser audio: no failures. Boot show: ready at 2.670 s, jitter at 2.883 s of the frame clock. Each second ");

        statistics.Reset();
        statistics.ShowReadySeconds.Should().BeNull();
        statistics.ShowJitterSeconds.Should().BeNull();
        statistics.Describe(null).Should().NotContain("Boot show");
    }

    [Fact]
    public void StatisticsReportEachSecondsAudioAndSilenceMarks()
    {
        FrameStatistics statistics = FrameStatistics.Create();
        statistics.AudioArrivedAt(TimeSpan.FromSeconds(0.5), 4800);
        statistics.SilenceMarkedAt(TimeSpan.FromSeconds(1.2), 300);
        statistics.SilenceMarkedAt(TimeSpan.FromSeconds(1.7), 400);

        statistics.Describe(null).Should().EndWith("audio arrived/silence marked): 0s 0/0 0/0/0 100ms/0ms; 1s 0/0 0/0/0 0ms/700ms.");
    }

    [Theory]
    [InlineData(1024, 768, 1024, 768, 100, 100, 100, 100)]
    [InlineData(2048, 1536, 1024, 768, 200, 200, 100, 100)]
    [InlineData(1500, 900, 1000, 600, 612, 150, 408, 100)]
    public void WindowInputMapsToTheScenesPoints(double width, double height, int sceneWidth, int sceneHeight, double x, double y, int sceneX, int sceneY)
    {
        var scene = new SKSizeI(sceneWidth, sceneHeight);
        OrbScene.TryToScene(x, y, width, height, scene, out SKPointI point).Should().BeTrue();
        point.Should().Be(new SKPointI(sceneX, sceneY));
        OrbScene.TryToScene(x, y, 0, height, scene, out SKPointI none).Should().BeFalse("a window with no area maps nothing");
        none.Should().Be(new SKPointI(-1, -1));
        OrbScene.TryToScene(x, y, width, height, SKSizeI.Empty, out _).Should().BeFalse("an empty scene maps nothing");
    }

    [Theory]
    [InlineData(1024, 768, 1920, 1080, 240, 0, 1440, 1080)]
    [InlineData(1024, 768, 1024, 1024, 0, 128, 1024, 768)]
    [InlineData(1024, 768, 2048, 1536, 0, 0, 2048, 1536)]
    public void AspectFitCentresTheImageWithoutChangingItsShape(int imageWidth, int imageHeight, int width, int height, float x, float y, float fitWidth, float fitHeight) =>
        OrbScene.AspectFit(imageWidth, imageHeight, width, height).Should().Be(SKRect.Create(x, y, fitWidth, fitHeight));

    [Fact]
    public void TheOrbDrawsOnAnyCanvasAndASpriteSurfaceThatCannotBeAllocatedFails()
    {
        using (OrbScene scene = OrbScene.Create((width, height) => SKSurface.Create(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul))))
        using (SKSurface target = SKSurface.Create(new SKImageInfo(OrbScene.Width, OrbScene.Height, SKColorType.Bgra8888, SKAlphaType.Premul)))
        {
            target.Canvas.Clear(SKColors.Black);
            scene.Draw(target.Canvas, 1.5, SKRect.Create(100, 200, 276, 276), OrbPose.AtRest(OrbLook.Idle));
            scene.Draw(target.Canvas, 1.5, SKRect.Create(700, 100, 0, 0), OrbPose.AtRest(OrbLook.Idle));
            using SKImage image = target.Snapshot();
            using SKBitmap pixels = SKBitmap.FromImage(image);
            pixels.GetPixel(238, 338).Should().NotBe(SKColors.Black, "the orb is drawn at its slot's centre");
            pixels.GetPixel(512, 384).Should().Be(SKColors.Black, "the orb stays inside its slot");
            pixels.GetPixel(98, 338).Should().Be(SKColors.Black, "the orb stays inside its slot");
            pixels.GetPixel(700, 100).Should().Be(SKColors.Black, "an empty slot draws nothing");
        }

        Action unavailable = () => OrbScene.Create((_, _) => null!);
        unavailable.Should().Throw<InvalidOperationException>().WithMessage("Cannot allocate the orb's sprite on the GPU.");
    }

    [Fact]
    public void EveryCrustLinkJoinsAnEvenCrustPointToOneOfItsTwoNearestNeighbours()
    {
        using OrbScene scene = OrbScene.Create((width, height) => SKSurface.Create(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul)));
        double[] points = scene.CrustPoints.ToArray();
        int[] links = scene.CrustLinks.ToArray();
        int count = points.Length / 3;

        links.Should().HaveCount(count * 2, "every second point has two links, each a pair of indexes");
        for (int index = 0; index < count; index += 2)
        {
            int from = index;
            int[] nearestTwo = Enumerable.Range(0, count)
                .Where(other => other != from)
                .OrderBy(other => DistanceSquared(points, from, other))
                .Take(2)
                .ToArray();
            int[] expected = [from, nearestTwo[0], from, nearestTwo[1]];
            links.AsSpan(index * 2, 4).ToArray().Should().Equal(expected, "crust point {0} is joined to each of its two nearest neighbours (denice-orb.js links.push(i, a, i, b))", from);
        }
    }

    private static double DistanceSquared(double[] points, int first, int second)
    {
        double dx = points[first * 3] - points[second * 3];
        double dy = points[(first * 3) + 1] - points[(second * 3) + 1];
        double dz = points[(first * 3) + 2] - points[(second * 3) + 2];
        return (dx * dx) + (dy * dy) + (dz * dz);
    }

    private void CloseWindowAfter(TimeSpan open)
    {
        long started = _clock.GetTimestamp();
        _host.Window.OpenWhen = () => _clock.GetElapsedTime(started) < open;
    }

    private BootShow Show() => BootShow.Create(_host.PlaySound, _startup);

    private int Run(string? recordingPath) =>
        _desktop.Run(_session, _startup, recordingPath, durationSeconds: null, RunControl.Create(), _clock, "cache", 0, TimeSpan.FromSeconds(10));
}
