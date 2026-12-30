// Copyright (c) Denice.ai. All rights reserved.

using System.Drawing;
using System.Globalization;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.Failures;
using Denice.Desktop;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;
using Denice.Desktop.Frames;
using Denice.Desktop.Recording;
using Denice.Desktop.Settings;
using Denice.Desktop.Startup;
using Denice.Engine;
using Denice.Scripting;
using Denice.Settings;
using Denice.TestHelpers;
using FluentAssertions;
using Microsoft.Extensions.Time.Testing;
using SkiaSharp;
using Xilium.CefGlue;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The one desktop run loop and its frames against a fake OS host and window, off the main thread, on every OS: start and
/// stop order, 60 Hz frame gating, the ten-second browser close, retention after a browser that did not close, graphics
/// failures captured in Chromium's callbacks and rethrown, the layout the window draws (the orb as the main camera zooms it), the frames' route into the shared
/// recording pipeline, the boot show's end on the start's timeline, the exit code, and the one statistics sentence. Each
/// test begins its own fake host's layer (<see cref="FakeDesktopHost.Begin"/>).
/// </summary>
public sealed class DesktopRunTests : IDisposable
{
    private const string Recording = "out.mp4";
    private const nint PageTexture = 0x1000;
    private const nint PopupTexture = 0x2000;

    // The loss in the cancellation test comes after the finish is planned and before the hit, which lands at the latest at
    // the show's latest jitter for a start proven at once.
    private const double LossAt = 3.0;
    private const double TheShowsLatestJitter = 7.0;
    private static readonly Uri StartupPage = new("data:text/html,startup");
    private readonly PacingClock _clock = new();
    private readonly IApplicationSession _session = FixedApplicationSession.Create(StartupPage);
    private readonly List<string> _startupLines = [];
    private readonly long _zero;
    private IStartupTimeline? _timeline;

    public DesktopRunTests() => _zero = _clock.GetTimestamp();

    // Made in the run's layer, on first use, so it follows that layer's transition to Online.
    private IStartupTimeline TheStartup => _timeline ??= new StartupTimeline(_zero, _startupLines.Add, () => { });

    public void Dispose() => _clock.Dispose();

    [Fact]
    public void ARunStartsAndStopsInTheDesignedOrder()
    {
        using var host = FakeDesktopHost.Begin(_clock);
        CloseWindowAfter(host, TimeSpan.FromMilliseconds(50));

        int exit = Run(host, Recording);

        exit.Should().Be(0);
        host.Events.Where(entry => !string.Equals(entry, "present", StringComparison.Ordinal)).Should().Equal(
            "window open 1024x768",
            "begin drawing",
            "encoder out.mp4",
            "audio start",
            "speech start",
            "browser start " + _session.StartupPage,
            "browser close",
            "encoder finish",
            "browser shutdown",
            "speech stop",
            "audio release",
            "end drawing",
            "window close");
        host.Events.IndexOf("present").Should().Be(3, "the first frame is rendered once the encoder exists, before the mixer starts");
        _session.Stopped.IsCompleted.Should().BeTrue("the session stops before the browser closes");
        host.Encoder.Calls.Should().Contain("end video");
        host.Desktop.LastRecordingError.Should().BeNull();
        _startupLines.Should().HaveCount(2, "the start writes main and the first presented frame once each, and is not ready");
        _startupLines[1].Should().StartWith("startup event=first-frame ms=");
    }

    [Fact]
    public void TheRunFinishesTheRecordingAndLeavesTheBrowserEngineUpUntilItsShutdown()
    {
        using var host = FakeDesktopHost.Begin(_clock);
        CloseWindowAfter(host, TimeSpan.FromMilliseconds(50));
        _ = host.Layer.Settings(s => s.Run(Recording));

        int exit = host.Desktop.Run(_session, TheStartup);

        exit.Should().Be(0);
        host.Events.Should().ContainInOrder("browser close", "encoder finish");
        host.Events.Should().NotContain(["browser shutdown", "speech stop", "audio release", "end drawing", "window close"], "CEF shuts down, and the desktop is released, only once the run's results are written");
        host.Encoder.Closes.Should().Be(1, "the recording is finished and released before CEF shuts down");
        Action again = () => host.Desktop.Run(_session, TheStartup);
        again.Should().Throw<InvalidOperationException>().WithMessage("A prior desktop run has not finished shutdown*", "a run that was not shut down keeps its window");

        host.Desktop.Shutdown().Should().Be(0);

        host.Events.Should().EndWith(["browser shutdown", "speech stop", "audio release", "end drawing", "window close"], "the frames thread releases the draw context before the window closes");
        host.Desktop.Shutdown().Should().Be(0, "a second shutdown has no run to end");
        host.Events.Count(entry => string.Equals(entry, "browser shutdown", StringComparison.Ordinal)).Should().Be(1);
    }

    [Fact]
    public void BrowserAudioHandedOverAfterThePageClosedDoesNotReachTheFinishedRecording()
    {
        using var host = FakeDesktopHost.Begin(_clock);
        CloseWindowAfter(host, TimeSpan.FromMilliseconds(50));
        _ = host.Layer.Settings(s => s.Run(Recording));
        int exit = host.Desktop.Run(_session, TheStartup);
        exit.Should().Be(0);
        int written = host.Encoder.AacInput.Writes.Count;
        host.Encoder.AacInput.Ended.Should().BeTrue("the recording finished once the page had closed");

        // What CEF's shutdown hands over: the mixer's last audio, the stream's end and a failure it found.
        IPlatformBrowserAudioSink sink = host.AudioSink;
        sink.OnAudioStarted(2, 48_000);
        sink.OnAudioPacket(Enumerable.Repeat(0.5f, 480 * 2).ToArray(), 480, 10_000);
        sink.OnAudioSilentThrough(10_100);
        sink.OnAudioStopped();
        sink.OnAudioError("1 redirected browser audio streams were still open after CEF shutdown.");
        host.Desktop.Shutdown().Should().Be(0);

        host.Encoder.AacInput.Writes.Should().HaveCount(written, "the finished recording takes no audio");
        host.Desktop.LastRecordingError.Should().BeNull("audio after the recording finished is not a recording failure");
        host.Desktop.LastAudioError.Should().Be("1 redirected browser audio streams were still open after CEF shutdown.", "a failure CEF's shutdown finds is still the run's audio failure");
    }

    [Fact]
    public void AFrameIsRenderedOncePerSixtyHertzSlot()
    {
        using var host = FakeDesktopHost.Begin(_clock);
        FrameStatistics statistics = FrameStatistics.Create();
        DesktopFrames frames = host.CreateFrames(RecordingPipeline.Create(), statistics, BootShow.Create());

        frames.Start(encoders: null);
        host.Window.Presented.Should().HaveCount(1, "starting renders the first frame");
        frames.Render();
        _clock.Advance(TimeSpan.FromMilliseconds(16));
        frames.Render();
        host.Window.Presented.Should().HaveCount(1, "the first 60 Hz slot lasts 16.7 ms");

        _clock.Advance(TimeSpan.FromMilliseconds(1));
        frames.Render();
        _clock.Advance(TimeSpan.FromMilliseconds(100));
        frames.Render();

        host.Window.Presented.Select(frame => frame.Seconds).Should().Equal(0, 0.017, 0.117);
        statistics.Frames.Should().Be(3, "a late frame renders once, skipping the missed slots");
    }

    [Fact]
    public void TheBrowserIsAskedForOneFramePerSlotWhetherOrNotTheSlotWasDrawn()
    {
        using var host = FakeDesktopHost.Begin(_clock);
        FrameStatistics statistics = FrameStatistics.Create();
        DesktopFrames frames = host.CreateFrames(RecordingPipeline.Create(), statistics, BootShow.Create());
        frames.TakeBrowserFrameRequest().Should().BeFalse("no frame is asked for before the frame clock starts");

        frames.Start(encoders: null);
        frames.TakeBrowserFrameRequest().Should().BeTrue("the first slot's frame is asked for");
        frames.TakeBrowserFrameRequest().Should().BeFalse("a slot's frame is asked for once");

        // Nothing more is drawn, as while the frames thread is held in a present or a recording (#250): the requests keep
        // the frame clock's schedule.
        _clock.Advance(TimeSpan.FromMilliseconds(17));
        frames.TakeBrowserFrameRequest().Should().BeTrue("a slot no frame was drawn in is still asked for");
        _clock.Advance(TimeSpan.FromMilliseconds(250));
        frames.TakeBrowserFrameRequest().Should().BeTrue();
        frames.TakeBrowserFrameRequest().Should().BeFalse("missed slots are skipped, never asked for late");
        host.Window.Presented.Should().HaveCount(1, "only the first frame was drawn");
        statistics.Describe(null).Should().Contain("0s 3/0 1/", "the three requests are counted in the frame clock's first second, beside its one frame");

        frames.FollowWindow(SKSizeI.Empty, SKSizeI.Empty);
        _clock.Advance(TimeSpan.FromMilliseconds(17));
        frames.TakeBrowserFrameRequest().Should().BeFalse("nothing is asked for while the window has no visible area, when nothing is drawn either");
    }

    [Fact]
    public void TheBrowserKeepsGettingFrameRequestsWhileTheFramesAreHeld()
    {
        using var host = FakeDesktopHost.Begin(_clock);
        host.FrameRunner.Held = true;
        CloseWindowAfter(host, TimeSpan.FromSeconds(1));

        _ = Run(host, recordingPath: null);

        host.Window.Presented.Should().HaveCount(1, "the held runner draws only the first frame");
        host.Script.BeginFrames.Should().BeInRange(59, 61, "the page's frames are asked for in every 60 Hz slot of the second, though none was drawn");
    }

    [Fact]
    public void TheLoopRunsAtSixtyFramesPerSecondUntilTheWindowCloses()
    {
        using var host = FakeDesktopHost.Begin(_clock);
        CloseWindowAfter(host, TimeSpan.FromSeconds(1));

        _ = Run(host, recordingPath: null);

        host.Desktop.LastFrameStatistics.Should().StartWith("Renderer: fake renderer. Rendered 60 frames; imported 0 browser frames.");
        host.Window.Pumps.Should().Be(1001, "the window's events are pumped every millisecond, and once more while the browser closes");
        host.Script.Pumps.Should().Be(1001);
        host.Window.OpenScopes.Should().Be(0, "every iteration's scope is closed");
        host.Window.Iterations.Should().Be(1001);
    }

    [Fact]
    public void TheLoopEndsWhenTheBrowserCloses()
    {
        using var host = FakeDesktopHost.Begin(_clock);
        host.Script.ClosesAfterPumps = 3;
        host.Window.OnPump = browser =>
        {
            if (!host.Script.CloseRequested)
            {
                browser.RequestClose();
            }
        };

        int exit = Run(host, recordingPath: null);

        exit.Should().Be(0);
        host.Script.Pumps.Should().Be(3);
        host.Events.Count(entry => string.Equals(entry, "browser close", StringComparison.Ordinal)).Should().Be(1, "a closed browser is not asked to close again");
        host.Window.Closes.Should().Be(1);
    }

    [Fact]
    public void ABrowserThatDoesNotCloseWithinTenSecondsFailsAndKeepsTheWindowAndMixer()
    {
        using var host = FakeDesktopHost.Begin(_clock);
        host.Script.ClosesAfterPumps = null;
        CloseWindowAfter(host, TimeSpan.FromMilliseconds(10));

        Action run = () => Run(host, recordingPath: null);

        run.Should().Throw<IOException>().WithMessage("Chromium did not close within ten seconds*");
        host.Events.Should().NotContain(["browser shutdown", "speech stop", "audio release", "window close"], "native callbacks may still reach them");
        host.Window.Closes.Should().Be(0);
        Action again = () => Run(host, recordingPath: null);
        again.Should().Throw<InvalidOperationException>().WithMessage("A prior desktop run has not finished shutdown*");
    }

    [Fact]
    public void WhatABrowserThatDidNotCloseLeavesRetained_IsKeptUndisposedAtShutdown_WithWhy()
    {
        using var host = FakeDesktopHost.Begin(_clock);
        host.Script.ClosesAfterPumps = null;
        CloseWindowAfter(host, TimeSpan.FromMilliseconds(10));
        Action run = () => Run(host, recordingPath: null);
        run.Should().Throw<IOException>();
        var hold = new DesktopShutdownHold();

        object[] retained = [ServiceLookup.Get<IDesktopWindow>(), ServiceLookup.Get<IFrameRunner>(), ServiceLookup.Get<BrowserMixer>(), ServiceLookup.Get<IMixerOutput>()];

        retained.Select(hold.Keeps).Should().AllBe(
            "Chromium did not close, so its callbacks may still reach it; the process's exit reclaims it",
            "the window, frames thread, mixer and its output stay retained while Chromium may call them");
        hold.Keeps(ServiceLookup.Get<IVideoEncoder>()).Should().BeNull("the recording was finished before the browser was asked to close");
        host.Window.Closes.Should().Be(0);
    }

    [Fact]
    public void AfterABrowserThatClosed_NothingIsKeptAtShutdown()
    {
        using var host = FakeDesktopHost.Begin(_clock);
        CloseWindowAfter(host, TimeSpan.FromMilliseconds(5));

        Run(host, recordingPath: null).Should().Be(0);

        new DesktopShutdownHold().Keeps(ServiceLookup.Get<IDesktopWindow>()).Should().BeNull("the desktop released everything once the browser closed");
    }

    [Fact]
    public void AWindowThatCannotOpenEndsTheRunBeforeTheMixerAndBrowserStart()
    {
        using var host = FakeDesktopHost.Begin(_clock);
        host.Window.OpenFailure = new InvalidOperationException("no GPU");

        Action run = () => Run(host, Recording);

        run.Should().Throw<InvalidOperationException>().WithMessage("no GPU");
        host.Events.Should().Equal(["window open 1024x768", "speech stop"], "the mixer never started, so it has no output to release");
        host.Desktop.LastFrameStatistics.Should().StartWith("Renderer: none. Rendered 0 frames;");
        _startupLines.Should().HaveCount(2, "a run that cannot open its window fails before any frame");
        _startupLines[1].Should().StartWith("startup event=failed ms=");
    }

    [Fact]
    public void ARecordingThatCannotStartEndsTheRunBeforeTheMixerAndBrowserStart()
    {
        using var host = FakeDesktopHost.Begin(_clock);
        host.Encoder.CaptureFailure = new RecordingException("encoder refused the frame");

        Action run = () => Run(host, Recording);

        run.Should().Throw<RecordingException>().WithMessage("*encoder refused the frame*");
        host.Events.Should().NotContain(["audio start", "speech start", "audio release"]);
        host.Events.Should().NotContain(entry => entry.StartsWith("browser start", StringComparison.Ordinal));
        host.Events.Should().EndWith(["speech stop", "end drawing", "window close"], "the frames thread releases the draw context before the window closes");
        host.Desktop.LastRecordingError.Should().Be(RecordingPipeline.NoVideoFrames, "the pipeline cancels a recording that accepted no frame and keeps that as the recording error");
    }

    [Fact]
    public void AWindowWhoseReleaseFailedEndsTheRunWithExitCodeOne()
    {
        using var host = FakeDesktopHost.Begin(_clock);
        host.Window.ReleaseFailed = true;
        CloseWindowAfter(host, TimeSpan.FromMilliseconds(5));

        Run(host, recordingPath: null).Should().Be(1);
    }

    [Fact]
    public void AnAcceleratedFrameOutsideItsTextureIsRecordedAndRethrownByTheLoop()
    {
        using var host = FakeDesktopHost.Begin(_clock);
        host.Window.OnPump = _ => Frames(host).OnAcceleratedFrame(new FakeFrame(PageTexture), CefColorType.Bgra8888, 100, 100, 50, 0, 60, 100, popup: false);

        Action run = () => Run(host, recordingPath: null);

        run.Should().Throw<CallbackFailedException>().WithMessage("The native BrowserFrame callback failed: *visible rectangle*")
            .WithInnerException<BrowserFrameException>();
        host.Window.Imports.Should().BeEmpty("a checked condition is recorded without reaching the window");
    }

    [Fact]
    public void AWindowImportFailureInsideTheCallbackIsRethrownWithItsCause()
    {
        using var host = FakeDesktopHost.Begin(_clock);
        host.Window.ImportFailure = new BrowserFrameException("Unsupported Chromium GPU color format 99.");
        host.Window.OnPump = _ => Frames(host).OnAcceleratedFrame(new FakeFrame(PageTexture), (CefColorType)99, 10, 10, 0, 0, 0, 0, popup: false);

        Action run = () => Run(host, recordingPath: null);

        run.Should().Throw<CallbackFailedException>().WithInnerException<BrowserFrameException>().WithMessage("*color format 99*");
    }

    [Fact]
    public void AFrameBeforeTheWindowExistsIsRecordedAsUnavailable()
    {
        using var host = FakeDesktopHost.Begin(_clock);
        Frames(host).OnAcceleratedFrame(new FakeFrame(PageTexture), CefColorType.Bgra8888, 10, 10, 0, 0, 0, 0, popup: false);
        CloseWindowAfter(host, TimeSpan.FromMilliseconds(5));

        Action run = () => Run(host, recordingPath: null);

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
        using var host = FakeDesktopHost.Begin(_clock);
        DesktopFrames frames = host.CreateFrames(RecordingPipeline.Create(), FrameStatistics.Create(), BootShow.Create());
        frames.Start(encoders: null);
        frames.HasPage.Should().BeFalse();

        frames.Popup(true, 1, 2, 30, 40);
        frames.Import(BrowserLayer.Popup, new FakeFrame(PopupTexture), CefColorType.Bgra8888, 30, 40, SKRect.Create(30, 40));
        frames.Import(BrowserLayer.Page, new FakeFrame(PageTexture), CefColorType.Rgba8888, 1024, 768, SKRect.Create(512, 384));
        _clock.Advance(TimeSpan.FromMilliseconds(17));
        frames.Render();
        frames.Popup(false, 1, 2, 30, 40);
        _clock.Advance(TimeSpan.FromMilliseconds(17));
        frames.Render();

        frames.HasPage.Should().BeTrue();
        host.Window.Imports.Should().Equal(
            new FakeDesktopWindow.Import(BrowserLayer.Popup, 0, PopupTexture, CefColorType.Bgra8888, 30, 40),
            new FakeDesktopWindow.Import(BrowserLayer.Page, 0, PageTexture, CefColorType.Rgba8888, 1024, 768));
        FakeDesktopWindow.Presentation shown = host.Window.Presented[^2];
        shown.PageSource.Should().Be(new PictureSource(0, SKRect.Create(512, 384)));
        shown.PopupSource.Should().Be(new PictureSource(0, SKRect.Create(30, 40)));
        shown.PopupDestination.Should().Be(SKRect.Create(1, 2, 30, 40));
        host.Window.Presented[^1].PopupSource.Should().BeNull("a hidden popup is not drawn");
        host.Window.Presented[0].PageSource.Should().BeNull("no page frame had arrived");
        host.Window.LockedCalls.Should().BeEmpty();
    }

    [Theory]
    [InlineData(1920, 1080, 1920, 1080)]
    [InlineData(2048, 1536, 1024, 768)]
    [InlineData(1200, 900, 800, 600)]
    public void TheSceneIsTheWindowsPointsOverItsWholeDrawable(int pixelWidth, int pixelHeight, int pointWidth, int pointHeight)
    {
        using var host = FakeDesktopHost.Begin(_clock);
        host.Window.PixelSize = new SKSizeI(pixelWidth, pixelHeight);
        host.Window.PointSize = new SKSizeI(pointWidth, pointHeight);
        DesktopFrames frames = host.CreateFrames(RecordingPipeline.Create(), FrameStatistics.Create(), BootShow.Create());

        frames.Start(encoders: null);

        FakeDesktopWindow.Presentation presented = host.Window.Presented.Single();
        presented.SceneSize.Should().Be(new SKSizeI(pointWidth, pointHeight), "one CSS pixel of the page is one window point");
        presented.SceneDestination.Should().Be(SKRect.Create(pixelWidth, pixelHeight), "nothing is letterboxed: the scene is the window");
        presented.WindowSize.Should().Be(new SKSizeI(pixelWidth, pixelHeight));
        presented.WindowDestination.Should().Be(SKRect.Create(pixelWidth, pixelHeight), "the composition is the drawable, copied 1:1");
        presented.OrbSlot.Should().Be(LayoutNumbers.Screen.NoneOrbSlot(new SKSizeI(pointWidth, pointHeight)), "before the page reports its slot, the orb is drawn from the first frame where the startup page will report it");
        presented.OrbSlot.Should().NotBeNull();
    }

    [Theory]
    [InlineData(1024, 768, 1024, 768, 0, 96, 1024, 576)]
    [InlineData(2048, 1536, 1024, 768, 0, 192, 2048, 1152)]
    [InlineData(1280, 738, 1280, 738, 0, 9, 1280, 720)]
    [InlineData(3000, 1080, 3000, 1080, 540, 0, 1920, 1080)]
    public void AFixedCompositionIsTheSceneAtOnePixelPerPointFittedIntoTheDrawable(int pixelWidth, int pixelHeight, int pointWidth, int pointHeight, int left, int top, int width, int height)
    {
        using var host = FakeDesktopHost.Begin(_clock);
        host.Window.PixelSize = new SKSizeI(pixelWidth, pixelHeight);
        host.Window.PointSize = new SKSizeI(pointWidth, pointHeight);
        var fixedSize = new SKSizeI(1920, 1080);
        DesktopFrames frames = host.CreateFrames(RecordingPipeline.Create(), FrameStatistics.Create(), BootShow.Create(), fixedSize);

        frames.Start(encoders: null);

        FakeDesktopWindow.Presentation presented = host.Window.Presented.Single();
        presented.SceneSize.Should().Be(fixedSize, "the page's viewport is the fixed size, one CSS pixel to one pixel");
        presented.SceneDestination.Should().Be(SKRect.Create(1920, 1080), "the composition is the fixed size, whatever the window");
        presented.Size.Should().Be(fixedSize);
        presented.WindowSize.Should().Be(new SKSizeI(pixelWidth, pixelHeight), "the window shows the composition in its own drawable");
        SKRectI.Round(presented.WindowDestination).Should().Be(SKRectI.Create(left, top, width, height), "the composition keeps its shape, centred with bars");
        presented.OrbSlot.Should().Be(LayoutNumbers.Screen.NoneOrbSlot(fixedSize), "the orb's first slot is laid out in the fixed scene");
        frames.Scene.Should().Be(fixedSize);
        frames.Composition.Should().Be(fixedSize);
        frames.Fit.Should().Be(new SceneFit(fixedSize));
    }

    [Fact]
    public void AFixedCompositionDoesNotFollowTheWindowWhoseDrawableStillDoes()
    {
        using var host = FakeDesktopHost.Begin(_clock);
        var fixedSize = new SKSizeI(1920, 1080);
        DesktopFrames frames = host.CreateFrames(RecordingPipeline.Create(), FrameStatistics.Create(), BootShow.Create(), fixedSize);
        frames.Start(encoders: null);

        frames.FollowWindow(new SKSizeI(800, 600), new SKSizeI(400, 300));
        _clock.Advance(TimeSpan.FromMilliseconds(17));
        frames.Render();

        FakeDesktopWindow.Presentation presented = host.Window.Presented[^1];
        presented.SceneSize.Should().Be(fixedSize);
        presented.SceneDestination.Should().Be(SKRect.Create(1920, 1080));
        presented.WindowSize.Should().Be(new SKSizeI(800, 600));
        SKRectI.Round(presented.WindowDestination).Should().Be(SKRectI.Create(0, 75, 800, 450));
        frames.Scene.Should().Be(fixedSize);
        frames.Composition.Should().Be(fixedSize);
    }

    [Fact]
    public void ThePageFollowsTheWindowAndInputMapsOverIt_WhenTheSceneFollowsTheWindow()
    {
        using var host = FakeDesktopHost.Begin(_clock);
        CloseWindowAfter(host, TimeSpan.FromMilliseconds(5));

        _ = Run(host, Recording);

        host.Window.Fits.Should().NotBeEmpty().And.OnlyContain(fit => fit == SceneFit.FollowsWindow);
    }

    [Fact]
    public void ARunRecordedAtAFixedSizeStartsThePageAndTheEncoderAtItNeverFollowsTheWindowAndMapsInputThroughTheFit()
    {
        using var host = FakeDesktopHost.Begin(_clock);
        host.Window.PixelSize = new SKSizeI(2048, 1284);
        host.Window.PointSize = new SKSizeI(1024, 642);
        host.Window.OnPump = _ =>
        {
            if (host.Window.Pumps == 2)
            {
                host.Window.PixelSize = new SKSizeI(1800, 1400);
                host.Window.PointSize = new SKSizeI(900, 700);
            }
        };
        CloseWindowAfter(host, TimeSpan.FromMilliseconds(100));

        host.Layer.Settings(s => s.Override(RecordingSettings.Size, new Size(1920, 1080)));
        _ = Run(host, Recording);

        host.Script.StartViewport.Should().Be(new SKSizeI(1920, 1080), "the page is laid out at the fixed size on every OS");
        host.Script.Viewports.Should().BeEmpty("the fixed scene never follows the window");
        host.Encoder.StartedSize.Should().Be(new SKSizeI(1920, 1080), "the recording is the fixed size, whatever the window");
        host.Window.Fits.Should().NotBeEmpty().And.OnlyContain(fit => fit == new SceneFit(new SKSizeI(1920, 1080)));
        host.Window.Presented[^1].SceneSize.Should().Be(new SKSizeI(1920, 1080));
        host.Window.Presented[^1].WindowSize.Should().Be(new SKSizeI(1800, 1400), "the window's drawable still follows the window");
        host.Desktop.LastFrameStatistics.Should().Contain(" captured frames into the video at 1920x1080;");
    }

    [Fact]
    public void ARunThatIsNotRecordedFollowsTheWindowWhateverTheRecordingSize()
    {
        using var host = FakeDesktopHost.Begin(_clock);
        host.Window.PointSize = new SKSizeI(1280, 800);
        CloseWindowAfter(host, TimeSpan.FromMilliseconds(5));

        host.Layer.Settings(s => s.Override(RecordingSettings.Size, new Size(1920, 1080)));
        _ = Run(host, null);

        host.Script.StartViewport.Should().Be(new SKSizeI(1280, 800), "only a recorded run is drawn at the fixed size");
        host.Window.Fits.Should().OnlyContain(fit => fit == SceneFit.FollowsWindow);
    }

    [Fact]
    public void ThePageStartsAtTheWindowsPointsFollowsItsResizesAndPlacesTheOrb()
    {
        using var host = FakeDesktopHost.Begin(_clock);
        var slot = SKRect.Create(374, 246, 276, 276);
        host.Window.PointSize = new SKSizeI(1280, 800);
        host.Window.OnPump = _ =>
        {
            if (host.Window.Pumps == 2)
            {
                host.Window.PointSize = new SKSizeI(900, 700);
                host.Script.OrbSlot = slot;
            }

            if (host.Window.Pumps == 3)
            {
                host.Window.PointSize = SKSizeI.Empty;
            }
        };
        CloseWindowAfter(host, TimeSpan.FromMilliseconds(100));

        _ = Run(host, null);

        host.Script.StartViewport.Should().Be(new SKSizeI(1280, 800));
        host.Script.Viewports.Should().Equal([new SKSizeI(900, 700)], "the browser follows a resize once, and never to an empty window");
        host.Window.Presented[^1].OrbSlot.Should().Be(slot);
        host.Script.BeginFrames.Should().BePositive("each tick in a new slot asks the browser for its frame");
        host.Script.BeginFrames.Should().BeLessThanOrEqualTo(host.Window.Presented.Count, "a frame is asked for at most once per slot, and only on a tick, after the browser starts");
    }

    [Fact]
    public void TheOrbZoomSetting_DrawsEveryFrameAtIt_FromTheFirst_HeldInsideTheAreaThePageReports()
    {
        using var host = FakeDesktopHost.Begin(_clock);
        var slot = SKRect.Create(128, 244, 272, 272);
        var area = SKRect.Create(16, 16, 496, 728);
        host.Window.PointSize = new SKSizeI(1280, 800);
        host.Window.OnPump = _ =>
        {
            if (host.Window.Pumps == 2)
            {
                host.Script.OrbSlot = slot;
                host.Script.OrbArea = area;
            }
        };
        CloseWindowAfter(host, TimeSpan.FromMilliseconds(100));
        host.Layer.Settings(settings => settings.Override(OrbSettings.Zoom, 2.0));

        _ = Run(host, null);

        SKRect none = LayoutNumbers.Screen.NoneOrbSlot(new SKSizeI(1280, 800))!.Value;
        host.Window.Presented[0].OrbSlot.Should().Be(MainCamera.Grow(none, 2), "the first frame, the boot show's, is drawn at the zoom; before the page reports, 200% fits the None layout's area");
        host.Window.Presented.Select(presented => presented.OrbSlot).Distinct().Should().BeSubsetOf(
            [MainCamera.Grow(none, 2), MainCamera.Grow(slot, 248.0 / 136)], "no frame is drawn at today's size first");
        host.Window.Presented[^1].OrbSlot.Should().Be(MainCamera.Grow(slot, 248.0 / 136), "the reported area holds the orb where it fills it");
        host.Console.Output.Split('\n').Where(line => line.StartsWith("orb camera=", StringComparison.Ordinal)).Select(line => line[..line.IndexOf(" ms=", StringComparison.Ordinal)])
            .Should().Equal("orb camera=main zoom=200%", "orb camera=main zoom=200% held=182% reason=fills-orb-area");
    }

    [Fact]
    public void ADiagnosticsScriptsOrbZoom_IsTheFirstDrawnFramesZoom_ThroughTheDiagnosticsProvider()
    {
        using var host = FakeDesktopHost.Begin(_clock);
        host.Window.PointSize = new SKSizeI(1280, 800);
        CloseWindowAfter(host, TimeSpan.FromMilliseconds(100));

        // The launch's own steps (DiagnosticsLaunch.Prepare): the script text passes the gates, and its settings are
        // attached as the Diagnostics provider before the desktop opens. Nothing overrides orb.zoom.
        ScriptProgram script = ScriptEngine.Create().Load("language: denice-script/1\nsettings:\n  orb.zoom: 200%\nrun:\n  - end:\n");
        SettingInputs.AttachDiagnostics([.. script.Settings.Select(setting => new SettingInput(setting.Name, setting.Text, string.Create(CultureInfo.InvariantCulture, $"Line {setting.Line}")))])
            .Should().BeEmpty();
        ServiceLookup.Get<ISettingsManager>().Describe(OrbSettings.Zoom).From.Should().Be(new SettingsProviderId("diagnostics"));

        _ = Run(host, null);

        SKRect none = LayoutNumbers.Screen.NoneOrbSlot(new SKSizeI(1280, 800))!.Value;
        host.Window.Presented.Should().NotBeEmpty();
        host.Window.Presented[0].OrbSlot.Should().Be(MainCamera.Grow(none, 2), "the first frame drawn is at the script's 200%");
        host.Window.Presented.Select(presented => presented.OrbSlot).Should().AllBeEquivalentTo(MainCamera.Grow(none, 2), "no frame is drawn at today's size");
    }

    [Fact]
    public void TheBootShowsThumpAndEndAreEachWrittenToTheStartsTimelineOnce_TheThumpFirst()
    {
        using var host = FakeDesktopHost.Begin(_clock);
        host.Script.Ready = true;
        FakeDesktopHost.ReportPartsUp();
        host.Window.OnPump = _ => Frames(host).OnAcceleratedFrame(new FakeFrame(PageTexture), CefColorType.Bgra8888, 1024, 768, 0, 0, 0, 0, popup: false);
        CloseWindowAfter(host, TimeSpan.FromSeconds(8));

        int exit = Run(host, recordingPath: null);

        exit.Should().Be(0);
        _startupLines.Should().Contain(line => line.StartsWith("startup event=ready ms=", StringComparison.Ordinal), "every step was proven and the boundary committed, so the show could play its jitter");
        _startupLines.Where(line => line.StartsWith("startup event=show-finished", StringComparison.Ordinal)).Should().ContainSingle("the run reports the show's end once, though it renders frames long after it");
        _startupLines.Where(line => line.StartsWith("startup event=thump", StringComparison.Ordinal)).Should().ContainSingle("the run reports the thump once, the moment a diagnostics run starts from");
        _startupLines.FindIndex(line => line.StartsWith("startup event=thump", StringComparison.Ordinal))
            .Should().BeLessThan(_startupLines.FindIndex(line => line.StartsWith("startup event=show-finished", StringComparison.Ordinal)), "the jitter starts before the show ends");
        host.Sounds.Should().ContainSingle("the page's lead and the committed hit meet at their planned frames as the show's sound, once").Which.Should().BeSameAs(HostSound.Inviting);
        host.LeadPage.Calls.Should().Equal(["prepare", "start", "release"], "the page prepares the lead once and starts it once, and its execution is released only when the run ends");
    }

    [Fact]
    public void APageThatHasLoadedButIsNotProvenReady_NeverReleasesTheThumpOrItsCue()
    {
        // #335, the failed Apple Silicon Alpha of December 28: the page loaded at 9.654 s and the start was declared complete,
        // the THUMP followed at 12.147 s, and the page first answered its pointer check at 16.451 s. Here the page loads and
        // nothing proves it ready: no graphics Up, no answered page check, no server, no browser audio.
        using var host = FakeDesktopHost.Begin(_clock);
        host.Script.Ready = true;
        host.Window.OnPump = _ => Frames(host).OnAcceleratedFrame(new FakeFrame(PageTexture), CefColorType.Bgra8888, 1024, 768, 0, 0, 0, 0, popup: false);
        CloseWindowAfter(host, TimeSpan.FromSeconds(8));

        _ = Run(host, recordingPath: null);

        _startupLines.Should().NotContain(line => line.StartsWith("startup event=thump", StringComparison.Ordinal), "a loaded page is a progress observation, never proof that the start is complete");
        host.Sounds.Should().BeEmpty("the cue's hit is withheld until every required result is proven, and the lead-in is never the host's to play");
    }

    [Theory]
    [InlineData((int)FakeLeadInPage.Playing.Silent, 0)]
    [InlineData((int)FakeLeadInPage.Playing.Interrupted, 0)]
    [InlineData((int)FakeLeadInPage.Playing.Exactly, 24_000)]
    public void ABrowserLeadThatIsSilentInterruptedOrLate_WithTheHostOutputHealthy_NeverGoesOnline(int plays, int lateFrames)
    {
        // Every step but the browser's audio is proven and the mixer runs: only the page's lead fails, muted, cut off partway,
        // or half a second later than its bound allows.
        using var host = ProvenRun((FakeLeadInPage.Playing)plays, lateFrames, mixerRuns: true);

        _startupLines.Should().NotContain(line => line.StartsWith("startup event=thump", StringComparison.Ordinal) || line.StartsWith("startup event=ready", StringComparison.Ordinal), "the warm-up was never proven, so the start never ends");
        host.Window.Presented.Should().OnlyContain(presented => presented.Look.Jitter == 0, "no thump is shown for a start that did not commit");
        host.LeadPage.Calls.Should().Equal(["prepare", "start", "release"], "the page is asked once, and the lost attempt releases it");
        host.SilentFrom(TheShowsLatestJitter).Should().BeTrue("no hit, and nothing of the lead, is heard after the attempt was lost");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5_760)]
    public void APreparedPageGetsTheArrivalWindowOnTheMixerClock(int delayFrames)
    {
        using var host = ProvenRun(FakeLeadInPage.Playing.Exactly, delayFrames, mixerRuns: true);
        string command = Assert.Single(OwnerLines(host), line => line.Contains("lead state=commanded", StringComparison.Ordinal));
        double advance = OwnerNumber(command, "heard-from") - OwnerNumber(command, "now-frame");

        advance.Should().BeInRange(StartupOwner.LeadArrivalBoundFrames - (MixerCore.SampleRate / 50), StartupOwner.LeadArrivalBoundFrames);
        _ = Assert.Single(_startupLines, line => line.StartsWith("startup event=thump", StringComparison.Ordinal));
    }

    [Fact]
    public void APageThatNeverPreparesTheLead_IsNeverAskedToStartIt_AndTheStartNeverEnds()
    {
        using var host = FakeDesktopHost.Begin(_clock);
        host.Script.Ready = true;
        host.LeadPage.Answers = false;
        FakeDesktopHost.ReportPartsUp();
        host.Window.OnPump = _ => Frames(host).OnAcceleratedFrame(new FakeFrame(PageTexture), CefColorType.Bgra8888, 1024, 768, 0, 0, 0, 0, popup: false);
        CloseWindowAfter(host, TimeSpan.FromSeconds(8));

        _ = Run(host, recordingPath: null);

        host.LeadPage.Calls.Should().Equal(["prepare", "release"], "nothing is planned or started before the page has prepared the lead");
        _startupLines.Should().NotContain(line => line.StartsWith("startup event=thump", StringComparison.Ordinal));
        host.Window.Presented.Should().OnlyContain(presented => presented.Look.Jitter == 0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AStartGoingOnline_HasItsFinalAnimationOnScreenAtTheDecision_AndOneMomentForReadyTheThumpAndItsEvent(bool reducedMotion)
    {
        using var host = FakeDesktopHost.Begin(_clock);
        host.Motion.On = reducedMotion;
        host.Script.Ready = true;
        FakeDesktopHost.ReportPartsUp();
        host.Window.OnPump = _ => Frames(host).OnAcceleratedFrame(new FakeFrame(PageTexture), CefColorType.Bgra8888, 1024, 768, 0, 0, 0, 0, popup: false);
        CloseWindowAfter(host, TimeSpan.FromSeconds(9));

        _ = Run(host, recordingPath: null);

        string online = OwnerLines(host).Should().ContainSingle(line => line.StartsWith("startup owner online attempt=1 ", StringComparison.Ordinal)).Subject;
        OwnerNumber(online, "animation-behind-ms").Should().BeLessThanOrEqualTo(OwnerNumber(online, "animation-allowed-ms"), "the frames drawn reach the decision");
        long transition = (long)OwnerNumber(online, "transition-ms");
        _startupLines.Should().ContainSingle(line => line.StartsWith("startup event=ready ", StringComparison.Ordinal)).Which.Should().Be($"startup event=ready ms={transition}");
        _startupLines.Should().ContainSingle(line => line.StartsWith("startup event=thump ", StringComparison.Ordinal)).Which.Should().Be($"startup event=thump ms={transition}");
    }

    [Fact]
    public void FramesStalledFromTheFinishsPlanThroughTheHitsCycle_RefuseTheBoundary_NamingTheFinalAnimation_AndTheStartStaysOffline()
    {
        using var host = FakeDesktopHost.Begin(_clock);
        host.Script.Ready = true;
        FakeDesktopHost.ReportPartsUp();
        host.Window.OnPump = _ =>
        {
            Frames(host).OnAcceleratedFrame(new FakeFrame(PageTexture), CefColorType.Bgra8888, 1024, 768, 0, 0, 0, 0, popup: false);

            // The frames thread stops drawing once the finish is planned; the mixer goes on to the hit's cycle.
            host.FrameRunner.Held |= host.Console.Output.Contains("startup owner finish state=planned", StringComparison.Ordinal);
        };
        CloseWindowAfter(host, TimeSpan.FromSeconds(9));

        _ = Run(host, recordingPath: null);

        string[] owner = OwnerLines(host);
        string end = owner.Should().ContainSingle(line => line.Contains(" cause=", StringComparison.Ordinal)).Subject;
        end.Should().StartWith("startup owner attempt=1 state=refused cause=animation-unfinished turn-shown=false behind-ms=", "no frame on screen showed the coin's turn finished, nor any frame near the decision");
        end.Should().Contain(" step=\"the final animation\" lead=Proven ");
        owner.Should().NotContain(line => line.StartsWith("startup owner online ", StringComparison.Ordinal));
        _startupLines.Should().NotContain(line => line.StartsWith("startup event=ready", StringComparison.Ordinal) || line.StartsWith("startup event=thump", StringComparison.Ordinal));
    }

    [Fact]
    public void AStallInTheFinishThatEndsBeforeTheDecision_IsMeasuredInTheOnlineEvent_AndDoesNotRefuseIt()
    {
        // The decision reads the frames on screen at its moment; a stall already over is reported, as a gap, not refused.
        using var host = FakeDesktopHost.Begin(_clock);
        host.Script.Ready = true;
        FakeDesktopHost.ReportPartsUp();
        long? stalledAt = null;
        host.Window.OnPump = _ =>
        {
            Frames(host).OnAcceleratedFrame(new FakeFrame(PageTexture), CefColorType.Bgra8888, 1024, 768, 0, 0, 0, 0, popup: false);
            if (stalledAt is null && host.Console.Output.Contains("startup owner finish state=planned", StringComparison.Ordinal))
            {
                stalledAt = _clock.GetTimestamp();
            }

            host.FrameRunner.Held = stalledAt is { } at && _clock.GetElapsedTime(at) < TimeSpan.FromMilliseconds(300);
        };
        CloseWindowAfter(host, TimeSpan.FromSeconds(9));

        _ = Run(host, recordingPath: null);

        string online = OwnerLines(host).Should().ContainSingle(line => line.StartsWith("startup owner online attempt=1 ", StringComparison.Ordinal)).Subject;
        OwnerNumber(online, "animation-longest-gap-ms").Should().BeGreaterThanOrEqualTo(300);
    }

    [Fact]
    public void TheRunEndingBetweenTheHitsCommitAndTheLoopsNextPass_StillPublishesTheOneTransition_AtItsOwnMoment()
    {
        using var host = FakeDesktopHost.Begin(_clock);
        host.Script.Ready = true;
        FakeDesktopHost.ReportPartsUp();
        host.Window.OnPump = _ => Frames(host).OnAcceleratedFrame(new FakeFrame(PageTexture), CefColorType.Bgra8888, 1024, 768, 0, 0, 0, 0, popup: false);

        // The window closes in the pass whose browser pump rendered the hit's cycle: the loop breaks before the owner's tick.
        bool committed = false;
        Action render = host.Script.OnPump!;
        host.Script.OnPump = () =>
        {
            render();
            committed |= ServiceLookup.Get<StartupOwner>().Committed;
        };
        long started = _clock.GetTimestamp();
        host.Window.OpenWhen = () => !committed && _clock.GetElapsedTime(started) < TimeSpan.FromSeconds(9);

        _ = Run(host, recordingPath: null);

        committed.Should().BeTrue();
        string online = OwnerLines(host).Should().ContainSingle(line => line.StartsWith("startup owner online attempt=1 ", StringComparison.Ordinal), "the committed transition is still published, once").Subject;
        long transition = (long)OwnerNumber(online, "transition-ms");
        _startupLines.Should().Contain($"startup event=ready ms={transition}").And.Contain($"startup event=thump ms={transition}");
    }

    [Theory]
    [InlineData("healthy")]
    [InlineData("early")]
    [InlineData("late")]
    [InlineData("other-failure-first-then-late")]
    public void AnOutputFailureBeforeTheTransition_LosesTheMixerOutputStep_AndNoOnlineThumpOrDiagnosticsStartFollows(string output)
    {
        // "early": the output device is lost before the start runs, before its steps begin. "late": a render failure once
        // the finish is planned, after the step was proven and before the hit's boundary. "healthy": no output failure.
        using var host = FakeDesktopHost.Begin(_clock);
        host.Script.Ready = true;
        FakeDesktopHost.ReportPartsUp();
        host.Window.OnPump = _ => Frames(host).OnAcceleratedFrame(new FakeFrame(PageTexture), CefColorType.Bgra8888, 1024, 768, 0, 0, 0, 0, popup: false);
        int diagnosticsStarts = 0;
        _timeline = new StartupTimeline(_zero, _startupLines.Add, () => { }, () => diagnosticsStarts++);
        if (string.Equals(output, "early", StringComparison.Ordinal))
        {
            _ = ServiceLookup.Get<MixerCore>().RecordFailure(CallbackSites.MixerRender, new AudioDeviceException("The output device was lost."));
        }

        bool failed = false;
        Action? pump = host.Script.OnPump;
        host.Script.OnPump = () =>
        {
            pump?.Invoke();
            if (!string.Equals(output, "healthy", StringComparison.Ordinal) && !string.Equals(output, "early", StringComparison.Ordinal) && !failed && OwnerLines(host).Any(line => line.StartsWith("startup owner finish state=planned", StringComparison.Ordinal)))
            {
                // "other-failure-first-then-late": a failure that is not the output's is the shared record's first, as a
                // recording drop would be, before the output's own failure.
                failed = true;
                if (string.Equals(output, "other-failure-first-then-late", StringComparison.Ordinal))
                {
                    _ = ServiceLookup.Get<MixerCore>().RecordFailure(CallbackSites.Redirection, new RedirectionException("A browser stream failed."));
                }

                _ = ServiceLookup.Get<MixerCore>().RecordFailure(CallbackSites.MixerRender, new InvalidOperationException("The render failed."));
            }
        };
        CloseWindowAfter(host, TimeSpan.FromSeconds(12));

        _ = Run(host, recordingPath: null);

        string[] owner = OwnerLines(host);
        if (string.Equals(output, "healthy", StringComparison.Ordinal))
        {
            string online = owner.Should().ContainSingle(line => line.StartsWith("startup owner online ", StringComparison.Ordinal)).Subject;
            online.Should().Contain("mixer output: ").And.Contain(" cycles rendered, no output failure since the mixer started");
            _startupLines.Should().ContainSingle(line => line.StartsWith("startup event=thump", StringComparison.Ordinal), "one THUMP");
            diagnosticsStarts.Should().Be(1);
            return;
        }

        // Lost before the boundary, the attempt ends lost; lost inside the boundary's decision, the boundary is refused.
        string end = string.Equals(output, "early", StringComparison.Ordinal)
            ? "startup owner attempt=1 state=lost cause=lost-step step=\"mixer output\""
            : "startup owner attempt=1 state=refused cause=unproven-step step=\"mixer output\"";
        EndedOfflineNaming(host, end, diagnosticsStarts);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ALeadPageCallThatFails_LosesBrowserAudioByName_AndNoOnlineThumpOrDiagnosticsStartFollows(bool startFails)
    {
        // The page refuses its prepare call, or, with the lead prepared and planned, its start call: the page call's failure
        // is the browser audio step's loss.
        using var host = FakeDesktopHost.Begin(_clock);
        host.Script.Ready = true;
        host.LeadPage.PrepareFails = !startFails;
        host.LeadPage.StartFails = startFails;
        FakeDesktopHost.ReportPartsUp();
        host.Window.OnPump = _ => Frames(host).OnAcceleratedFrame(new FakeFrame(PageTexture), CefColorType.Bgra8888, 1024, 768, 0, 0, 0, 0, popup: false);
        int diagnosticsStarts = 0;
        _timeline = new StartupTimeline(_zero, _startupLines.Add, () => { }, () => diagnosticsStarts++);
        CloseWindowAfter(host, TimeSpan.FromSeconds(9));

        _ = Run(host, recordingPath: null);

        EndedOfflineNaming(host, "startup owner attempt=1 state=lost cause=lost-step step=\"browser audio\" lead=", diagnosticsStarts);
        string[] calls = startFails ? ["prepare", "start", "release"] : ["prepare", "release"];
        host.LeadPage.Calls.Should().Equal(calls);
    }

    [Fact]
    public void AStartStillWaitingWhenItsLimitPasses_EndsOnceNamingTheCheckItLacked_AndStaysOffline()
    {
        // A limit injected for the test: production fixes none.
        using var host = FakeDesktopHost.Begin(_clock);
        host.StartupLimit = TimeSpan.FromSeconds(2);
        host.Script.Ready = true;
        host.LeadPage.Answers = false;
        FakeDesktopHost.ReportPartsUp();
        host.Window.OnPump = _ => Frames(host).OnAcceleratedFrame(new FakeFrame(PageTexture), CefColorType.Bgra8888, 1024, 768, 0, 0, 0, 0, popup: false);
        CloseWindowAfter(host, TimeSpan.FromSeconds(8));

        _ = Run(host, recordingPath: null);

        string[] owner = OwnerLines(host);
        string[] ends = [.. owner.Where(line => line.Contains(" state=", StringComparison.Ordinal) && line.Contains(" cause=", StringComparison.Ordinal))];
        ends.Should().ContainSingle("the attempt ends once");
        ends[0].Should().StartWith("startup owner attempt=1 state=lost cause=timeout step=\"browser audio\" lead=unplanned ms=", "the end names the check the start still lacked");
        OwnerMilliseconds(ends[0]).Should().BeGreaterThanOrEqualTo(2000, "the limit counts from the attempt's begin, which is on or after the run clock's zero");
        owner.Should().NotContain(line => line.StartsWith("startup owner online ", StringComparison.Ordinal), "a start that timed out stays offline");
        _startupLines.Should().NotContain(line => line.StartsWith("startup event=thump", StringComparison.Ordinal));
        host.LeadPage.Calls.Should().Equal(["prepare", "release"], "the timed-out attempt released the page's lead");
        host.Window.Presented.Should().OnlyContain(presented => presented.Look.Jitter == 0);
    }

    [Fact]
    public void AStartCommittedBeforeItsLimit_StaysOnline_AndTheLimitPassingLaterEndsNothing()
    {
        // A limit injected for the test: production fixes none. It passes after the commit, while the run goes on.
        using var host = FakeDesktopHost.Begin(_clock);
        host.StartupLimit = TimeSpan.FromSeconds(7.5);
        host.Script.Ready = true;
        FakeDesktopHost.ReportPartsUp();
        host.Window.OnPump = _ => Frames(host).OnAcceleratedFrame(new FakeFrame(PageTexture), CefColorType.Bgra8888, 1024, 768, 0, 0, 0, 0, popup: false);
        CloseWindowAfter(host, TimeSpan.FromSeconds(9));

        _ = Run(host, recordingPath: null);

        string[] owner = OwnerLines(host);
        string online = owner.Should().ContainSingle(line => line.StartsWith("startup owner online attempt=1 ", StringComparison.Ordinal)).Subject;
        OwnerMilliseconds(online).Should().BeLessThan(7500, "the start committed before its limit");
        owner.Should().NotContain(line => line.Contains(" cause=", StringComparison.Ordinal), "nothing ends a committed start");
        _startupLines.Should().Contain(line => line.StartsWith("startup event=thump", StringComparison.Ordinal));
    }

    [Fact]
    public void AStartLimitOfZeroOrLess_IsRefused()
    {
        foreach (TimeSpan limit in new[] { TimeSpan.Zero, TimeSpan.FromSeconds(-1) })
        {
            using TestLayer layer = TestLookup.Begin(Unfaked.Fail).Shared(_ => new StartupOwner(limit));
            Action make = () => ServiceLookup.Get<StartupOwner>();
            make.Should().Throw<Exception>().Where(error => error is ArgumentOutOfRangeException || error.InnerException is ArgumentOutOfRangeException, "a limit must be greater than zero");
        }
    }

    [Fact]
    public void AMixerThatNeverRuns_NeverCommits_SoNoThumpJitterOrDiagnosticsStart()
    {
        // The frames reach the jitter's moment with no audio cycle ever deciding it: the jitter only reads the decision.
        using var host = ProvenRun(FakeLeadInPage.Playing.Exactly, 0, mixerRuns: false);

        _startupLines.Should().NotContain(line => line.StartsWith("startup event=thump", StringComparison.Ordinal));
        host.Window.Presented.Should().OnlyContain(presented => presented.Look.Jitter == 0, "the frames never commit the start themselves");
    }

    [Fact]
    public void AStatusPartGoingDownAfterItsProof_BeforeTheHit_DoesNotHoldTheStart_OneThumpFollows()
    {
        using var host = FakeDesktopHost.Begin(_clock);
        host.Script.Ready = true;
        FakeDesktopHost.ReportPartsUp();
        long started = _clock.GetTimestamp();
        bool down = false;
        host.Window.OnPump = _ =>
        {
            Frames(host).OnAcceleratedFrame(new FakeFrame(PageTexture), CefColorType.Bgra8888, 1024, 768, 0, 0, 0, 0, popup: false);
            if (!down && _clock.GetElapsedTime(started) >= TimeSpan.FromSeconds(LossAt))
            {
                down = true;
                ServiceLookup.Get<IStatus>().Report(IStatus.WebEnginePage, PartState.Down, "the renderer exited");
            }
        };
        CloseWindowAfter(host, TimeSpan.FromSeconds(8));

        _ = Run(host, recordingPath: null);

        // The page proved ready for this start before its Down: the Down is the page status's to degrade and recover.
        _startupLines.Should().ContainSingle(line => line.StartsWith("startup event=thump", StringComparison.Ordinal), "a later Down alone never holds the transition");
        OwnerLines(host).Should().ContainSingle(line => line.StartsWith("startup owner online ", StringComparison.Ordinal));
    }

    [Fact]
    public void TheBootShowNeverHandsTheMixerTheStaticAndHum_TheyMustComeFromThePage()
    {
        // #335: Lead-in 50's static and hum exist to prove the browser's audio path, so the application page plays them through
        // Web Audio; the host may only ever play the hit, from the cue on, and only once the transition is committed.
        using var host = FakeDesktopHost.Begin(_clock);
        DesktopFrames frames = host.CreateFrames(RecordingPipeline.Create(), FrameStatistics.Create(), BootShow.Create());
        frames.Start(encoders: null);

        _ = frames.PlanFinish(3, static () => true);

        host.Sounds.Should().BeEmpty("planning the finish plays nothing: a host sound with a lead before its cue would substitute for the browser's static and hum");
    }

    [Fact]
    public void AWindowWithNoVisibleAreaRendersNothingAndKeepsItsSlot()
    {
        using var host = FakeDesktopHost.Begin(_clock);
        host.Window.PixelSize = SKSizeI.Empty;
        DesktopFrames frames = host.CreateFrames(RecordingPipeline.Create(), FrameStatistics.Create(), BootShow.Create());
        frames.Start(encoders: null);
        host.Window.Presented.Should().BeEmpty();

        // The window's size reaches the frames from the main thread (DesktopFrames.FollowWindow), never from the window.
        frames.FollowWindow(new SKSizeI(800, 600), new SKSizeI(800, 600));
        frames.Render();

        host.Window.Presented.Single().Seconds.Should().Be(0, "the slot was not taken while the window had no area");
    }

    [Fact]
    public void TheOrbsSpriteIsDrawnOnTheDrawContextAndReleasedWhenDrawingEnds()
    {
        using var host = FakeDesktopHost.Begin(_clock);
        DesktopFrames frames = host.CreateFrames(RecordingPipeline.Create(), FrameStatistics.Create(), BootShow.Create());
        host.Window.CreatedSurfaces.Should().BeEmpty("nothing is drawn before the frames start");

        frames.Start(encoders: null);
        host.Window.CreatedSurfaces.Should().Equal([OrbScene.SpriteAtlas], "one surface holds both sprites: the active core's square and the crust's round dot");
        frames.EndDrawing();

        host.Window.Drawing.Should().BeFalse();
        host.Events.Should().ContainInOrder("begin drawing", "present", "end drawing");
    }

    [Fact]
    public void WhenDrawingEnds_TheFramesDisposeTheOrbsStage_AndWithItTheBootShowsFigure()
    {
        using var host = FakeDesktopHost.Begin(_clock);
        OrbFigure boot = OrbFigures.Of(BootLogo.Content(null, null));
        ServiceLookup.Get<OrbStack>().Boot(boot, BootLogo.Content(null, null));
        DesktopFrames frames = host.CreateFrames(RecordingPipeline.Create(), FrameStatistics.Create(), BootShow.Create());
        frames.Start(encoders: null);
        OrbFigureTests.Released(boot).Should().BeFalse("the stage owns the boot show's figure while it plays");

        frames.EndDrawing();

        OrbFigureTests.Released(boot).Should().BeTrue("the frames dispose the stage after their last frame, and the stage what it holds");
    }

    [Fact]
    public void EachRenderedFrameIsSubmittedToTheEncoderAtItsSlotAndTheStatisticsKeepTheCounts()
    {
        using var host = FakeDesktopHost.Begin(_clock);
        CloseWindowAfter(host, TimeSpan.FromMilliseconds(50));

        _ = Run(host, Recording);

        host.Encoder.StartedSize.Should().Be(new SKSizeI(1024, 768));
        host.Encoder.Captured.Should().Equal(0, 1, 2);
        host.Desktop.LastFrameStatistics.Should().Contain("Rendered 3 frames; imported 0 browser frames. Recorder accepted 3 captured frames into the video at 1024x768; dropped 0 while the encoder was busy.")
            .And.Contain("Browser audio: no failures. Each second (browser frames asked/imported; frames rendered/captured/dropped/screen skipped; main-thread import ms/waiting for a picture ms; audio arrived/silence marked): 0s ")
            .And.Contain(" 3/3/0/0 0ms/0ms 0ms/0ms.", "the run's three frames all fall in its first second, each captured and none skipped on screen, no import or picture wait, and no browser audio or silence mark arrives");
    }

    [Fact]
    public void TheRecordingIsAtTheWindowsEvenPixelSize()
    {
        using var host = FakeDesktopHost.Begin(_clock);
        host.Window.PixelSize = new SKSizeI(1023, 767);
        CloseWindowAfter(host, TimeSpan.FromMilliseconds(5));

        _ = Run(host, Recording);

        host.Encoder.StartedSize.Should().Be(new SKSizeI(1024, 768));
    }

    [Fact]
    public void ARecordingFailureAfterTheFirstFrameIsShownInTheTitleAndTheRunContinues()
    {
        using var host = FakeDesktopHost.Begin(_clock);
        host.Window.OnPump = _ =>
        {
            if (host.Encoder.Captured.Count > 0)
            {
                host.Encoder.CaptureFailure = new RecordingException("fake encoder error");
            }
        };
        CloseWindowAfter(host, TimeSpan.FromMilliseconds(50));

        int exit = Run(host, Recording);

        exit.Should().Be(0);
        host.Desktop.LastRecordingError.Should().StartWith("fake encoder error");
        host.Window.Titles.Should().Equal([RecordingPipeline.FailedTitle + host.Desktop.LastRecordingError], "the error is shown once, when it is first kept");
        host.Desktop.LastFrameStatistics.Should().Contain("Rendered 3 frames");
    }

    [Fact]
    public void TheFirstBrowserAudioFailureIsKeptWithoutARecordingAndReportedInTheStatistics()
    {
        using var host = FakeDesktopHost.Begin(_clock);
        IPlatformBrowserAudioSink sink = host.AudioSink;
        host.Desktop.LastFrameStatistics.Should().EndWith("Browser audio: no failures.");

        sink.OnAudioStarted(2, 48_000);
        sink.OnAudioPacket(new float[240 * 2], 240, 5);
        sink.OnAudioStopped();
        sink.OnAudioError("The output device was lost.");
        sink.OnAudioError("a later failure");

        host.Desktop.LastAudioError.Should().Be("The output device was lost.");
        host.Desktop.LastRecordingError.Should().BeNull();
        host.Desktop.LastFrameStatistics.Should().EndWith("Browser audio: FAILED: The output device was lost.");
    }

    [Fact]
    public void TheBrowserAudioStreamsFormatReachesTheRecordingBeforeItsFirstPacket_WhenPostedWorkWaitsForThePass()
    {
        using var host = FakeDesktopHost.Begin(_clock);

        // As on the frames thread: each pass hands the browser's queued audio over first, then runs posted work.
        host.FrameRunner.HoldsPostedWork = true;
        IPlatformBrowserAudioSink sink = host.AudioSink;
        long started = _clock.GetTimestamp();
        bool sent = false;
        host.Window.OpenWhen = () =>
        {
            if (!sent && host.FrameRunner.IsOpen)
            {
                sent = true;
                sink.OnAudioStarted(2, 48_000);
                sink.OnAudioPacket(Enumerable.Repeat(0.5f, 480 * 2).ToArray(), 480, 10);
            }

            return _clock.GetElapsedTime(started) < TimeSpan.FromMilliseconds(50);
        };

        int exit = Run(host, Recording);

        exit.Should().Be(0);
        sent.Should().BeTrue("the audio was sent while the run's frames were open");
        host.Desktop.LastRecordingError.Should().BeNull("the stream's format reached the recording before its first packet");
        host.Desktop.LastAudioError.Should().BeNull();
    }

    [Fact]
    public void BrowserAudioPacketsTheRecordingsThreadHasNoRoomFor_AreDroppedAndReportedAsTheAudioFailure()
    {
        using var host = FakeDesktopHost.Begin(_clock);
        IPlatformBrowserAudioSink sink = host.AudioSink;
        float[] cycle = new float[4096 * 2];

        // No frames thread drains the queue: 2 s of stereo at 48 kHz holds 23 full cycles, so the last 7 are dropped.
        for (int packet = 0; packet < 30; packet++)
        {
            sink.OnAudioPacket(cycle, 4096, packet);
        }

        sink.OnAudioStopped();

        host.Desktop.LastAudioError.Should().Be("7 browser audio packets were dropped because the recording's thread fell behind.");
    }

    [Fact]
    public void StatisticsReportMeansPerFrameAndTheAudioFailure()
    {
        FrameStatistics statistics = FrameStatistics.Create();
        statistics.Describe("boom").Should().Be("Renderer: none. Rendered 0 frames; imported 0 browser frames. Recorder accepted 0 captured frames into the video at 0x0; dropped 0 while the encoder was busy. Mean GPU render: 0.00 ms; recording capture: 0.00 ms. Browser audio: FAILED: boom");

        statistics.Frames = 4;
        statistics.RenderMilliseconds = 10;
        statistics.CaptureMilliseconds = 2;
        statistics.Describe(null).Should().Contain("Mean GPU render: 2.50 ms; recording capture: 0.50 ms.");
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
    public void StatisticsKeepTheFiveLongestIntervalsBetweenFramesWithWhereTheirTimeWentUntilReset()
    {
        FrameStatistics statistics = FrameStatistics.Create();
        for (int frame = 0; frame < 7; frame++)
        {
            statistics.FrameInterval(TimeSpan.FromSeconds(frame), TimeSpan.FromSeconds(frame + 0.5), new FrameStatistics.FrameTiming(1, 10 * frame, frame % 2 == 0, 2), work: 3, waiting: 4);
        }

        statistics.Describe(null).Should().EndWith(
            " Longest intervals between rendered frames on the frames thread (frame clock seconds, milliseconds = the earlier frame's layout + present + recording and signal, then posted work + waiting for the next frame): "
                + "6.000-6.500 s 70 ms = 1 + 60 to screen + 2 + 3 + 4; 5.000-5.500 s 60 ms = 1 + 50 off screen + 2 + 3 + 4; 4.000-4.500 s 50 ms = 1 + 40 to screen + 2 + 3 + 4; "
                + "3.000-3.500 s 40 ms = 1 + 30 off screen + 2 + 3 + 4; 2.000-2.500 s 30 ms = 1 + 20 to screen + 2 + 3 + 4.",
            "the five longest are kept, longest first, each with the earlier frame's parts and the time after it");

        statistics.Reset();
        statistics.Describe(null).Should().NotContain("Longest intervals");
    }

    [Fact]
    public void TheTimelineNamesEachStallOfTheFrameLoopAfterAMomentAndListsItsSteps()
    {
        var clock = new FakeTimeProvider();
        long At(double milliseconds) => (long)(milliseconds * clock.TimestampFrequency / 1000);
        FrameStatistics statistics = FrameStatistics.Create();
        statistics.FrameTimed(0.983, At(990), new FrameStatistics.FrameTiming(1, 2, false, 1), work: 0, waiting: 0);
        statistics.FrameTimed(1.000, At(995), new FrameStatistics.FrameTiming(1, 5, false, 2), work: 0, waiting: 1);
        statistics.BrowserFrameAsked(TimeSpan.FromSeconds(1.004), At(1004));
        statistics.BrowserFrameImported(TimeSpan.FromSeconds(1.010), TimeSpan.FromMilliseconds(4), TimeSpan.Zero, At(1010));
        statistics.FrameTimed(1.017, At(1012), new FrameStatistics.FrameTiming(0, 300, true, 2), work: 0, waiting: 9);
        statistics.BrowserFrameAsked(TimeSpan.FromSeconds(1.314), At(1314));
        statistics.BrowserFrameImported(TimeSpan.FromSeconds(1.330), TimeSpan.FromMilliseconds(3), TimeSpan.Zero, At(1330));
        statistics.FrameTimed(1.333, At(1400), new FrameStatistics.FrameTiming(0, 2, true, 70), work: 55, waiting: 30);
        statistics.BrowserFrameAsked(TimeSpan.FromSeconds(1.6), At(1600));
        statistics.FrameTimed(2.000, At(2000), new FrameStatistics.FrameTiming(0, 2, true, 1), work: 0, waiting: 400);

        statistics.Timeline(At(1000), TimeSpan.FromMilliseconds(500), clock).Should().Be(
            "Host frame loop for 500 ms from here, stalls of 50 ms or more: +4 310 ms with no frame request sent to Chromium; +10 320 ms with no browser frame imported; "
                + "+12 300 ms in present to screen of frame 1.017 s; +314 286 ms with no frame request sent to Chromium; +315 55 ms in posted work on the frames thread before frame 1.333 s; "
                + "+402 70 ms in recording of frame 1.333 s. Its steps (ms from here; frame: its frame-clock time, layout/present/recording ms; request: a frame request sent to Chromium; "
                + "import: a browser frame imported, ms on the main thread): -5 frame 1.000 s 1/5 off screen/2, +4 request, +10 import 4, +12 frame 1.017 s 0/300 to screen/2, +314 request, "
                + "+330 import 3, +400 frame 1.333 s 0/2 to screen/70.",
            "a frame that ended before the moment and one whose wait began after the window are left out, and a gap reaching into the window is a stall");

        statistics.Reset();
        statistics.Timeline(At(1000), TimeSpan.FromMilliseconds(500), clock).Should().Contain("stalls of 50 ms or more: none.").And.EndWith("on the main thread): none.");
    }

    [Fact]
    public void StatisticsReportEachSecondsAudioAndSilenceMarks()
    {
        FrameStatistics statistics = FrameStatistics.Create();
        statistics.AudioArrivedAt(TimeSpan.FromSeconds(0.5), 4800);
        statistics.SilenceMarkedAt(TimeSpan.FromSeconds(1.2), 300);
        statistics.SilenceMarkedAt(TimeSpan.FromSeconds(1.7), 400);

        statistics.Describe(null).Should().EndWith("audio arrived/silence marked): 0s 0/0 0/0/0/0 0ms/0ms 100ms/0ms; 1s 0/0 0/0/0/0 0ms/0ms 0ms/700ms.");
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

    [Theory]
    [InlineData(1024, 768, 1024, 768, 100, 100, 100, 100)]
    [InlineData(2048, 1536, 1024, 768, 200, 200, 100, 100)]
    [InlineData(1500, 900, 1000, 600, 612, 150, 408, 100)]
    [InlineData(1023.2, 640.5, 1023, 641, 1000.4, 640.4, 1000, 640)]
    public void InputOverAWindowThatIsTheSceneMapsExactlyAsBefore(double width, double height, int sceneWidth, int sceneHeight, double x, double y, int sceneX, int sceneY)
    {
        var scene = new SKSizeI(sceneWidth, sceneHeight);
        SceneFit.FollowsWindow.TryToScene(x, y, width, height, scene, out SKPointI point).Should().BeTrue();
        OrbScene.TryToScene(x, y, width, height, scene, out SKPointI before).Should().BeTrue();
        point.Should().Be(before, "a scene that follows the window maps through the whole window, as before");
        point.Should().Be(new SKPointI(sceneX, sceneY));
        SceneFit.FollowsWindow.TryToScene(-10, -10, width, height, scene, out SKPointI outside).Should().BeTrue("a captured point outside the window still maps");
        outside.Should().Be(new SKPointI((int)(-10 * sceneWidth / width), (int)(-10 * sceneHeight / height)));
    }

    [Theory]
    [InlineData(1024, 768, 512, 384, 960, 540)]
    [InlineData(1024, 768, 0, 96, 0, 0)]
    [InlineData(1024, 768, 1023, 671, 1918, 1078)]
    [InlineData(3000, 1080, 540, 0, 0, 0)]
    [InlineData(3000, 1080, 1500, 540, 960, 540)]
    [InlineData(2048, 1152, 1024, 576, 960, 540)]
    public void InputOverAFixedSceneMapsThroughTheFittedRectangle(double width, double height, double x, double y, int sceneX, int sceneY)
    {
        var fit = new SceneFit(new SKSizeI(1920, 1080));

        fit.TryToScene(x, y, width, height, new SKSizeI(1, 1), out SKPointI point).Should().BeTrue();

        point.Should().Be(new SKPointI(sceneX, sceneY), "the window's own content size plays no part in a fixed scene");
    }

    [Theory]
    [InlineData(1024, 768, 512, 50)]
    [InlineData(1024, 768, 512, 700)]
    [InlineData(1024, 768, 0, 0)]
    [InlineData(3000, 1080, 100, 540)]
    [InlineData(3000, 1080, 2900, 540)]
    public void InputInABarBesideAFixedSceneMapsToNothing(double width, double height, double x, double y)
    {
        var fit = new SceneFit(new SKSizeI(1920, 1080));

        fit.TryToScene(x, y, width, height, SKSizeI.Empty, out SKPointI point).Should().BeFalse();

        point.Should().Be(new SKPointI(-1, -1));
    }

    [Fact]
    public void InputOutsideTheWindowMapsThroughTheFitAndAWindowOrSceneWithNoAreaMapsNothing()
    {
        var fit = new SceneFit(new SKSizeI(1920, 1080));

        fit.TryToScene(-1024, 384, 1024, 768, SKSizeI.Empty, out SKPointI captured).Should().BeTrue("a captured drag beyond the window keeps mapping");
        captured.Should().Be(new SKPointI(-1920, 540));
        fit.TryToScene(10, 10, 0, 768, SKSizeI.Empty, out SKPointI none).Should().BeFalse("a window with no area maps nothing");
        none.Should().Be(new SKPointI(-1, -1));
        OrbScene.TryToFittedScene(10, 10, 1024, 768, SKSizeI.Empty, out _).Should().BeFalse("an empty scene maps nothing");
    }

    [Fact]
    public void TheOrbDrawsOnAnyCanvasAndASpriteSurfaceThatCannotBeAllocatedFails()
    {
        using (OrbScene scene = OrbScene.Create((width, height) => SKSurface.Create(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul))))
        using (SKSurface target = SKSurface.Create(new SKImageInfo(SceneDrawing.Width, SceneDrawing.Height, SKColorType.Bgra8888, SKAlphaType.Premul)))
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

    private static IPlatformBrowserFrameSink Frames(FakeDesktopHost host) => host.FrameSink;

    private static string[] OwnerLines(FakeDesktopHost host) =>
        [.. host.Console.Output.Split('\n').Where(line => line.StartsWith("startup owner ", StringComparison.Ordinal))];

    private static double OwnerNumber(string line, string name)
    {
        int at = line.IndexOf(" " + name + "=", StringComparison.Ordinal);
        at.Should().BeGreaterThan(0, $"the line names {name}");
        string rest = line[(at + name.Length + 2)..];
        return double.Parse(rest[..rest.IndexOf(' ', StringComparison.Ordinal)], CultureInfo.InvariantCulture);
    }

    private static long OwnerMilliseconds(string line) =>
        long.Parse(line[(line.LastIndexOf(" ms=", StringComparison.Ordinal) + 4)..], CultureInfo.InvariantCulture);

    private FakeDesktopHost ProvenRun(FakeLeadInPage.Playing plays, int lateFrames, bool mixerRuns)
    {
        var host = FakeDesktopHost.Begin(_clock);
        host.Script.Ready = true;
        host.LeadPage.Plays = plays;
        host.LeadPage.LateFrames = lateFrames;
        host.MixerRuns = mixerRuns;
        FakeDesktopHost.ReportPartsUp();
        host.Window.OnPump = _ => Frames(host).OnAcceleratedFrame(new FakeFrame(PageTexture), CefColorType.Bgra8888, 1024, 768, 0, 0, 0, 0, popup: false);
        CloseWindowAfter(host, TimeSpan.FromSeconds(8));
        _ = Run(host, recordingPath: null);
        return host;
    }

    private void CloseWindowAfter(FakeDesktopHost host, TimeSpan open)
    {
        long started = _clock.GetTimestamp();
        host.Window.OpenWhen = () => _clock.GetElapsedTime(started) < open;
    }

    private int Run(FakeDesktopHost host, string? recordingPath)
    {
        _ = host.Layer.Settings(s => s.Run(recordingPath));
        return host.Desktop.RunAndShutDown(desktop => desktop.Run(_session, TheStartup));
    }

    // The start ended once, offline, naming the step in its end line: no online line, no ready or thump marker, no diagnostics
    // start and no online frame.
    private void EndedOfflineNaming(FakeDesktopHost host, string endStart, int diagnosticsStarts)
    {
        string[] owner = OwnerLines(host);
        string end = owner.Should().ContainSingle(line => line.Contains(" cause=", StringComparison.Ordinal), "the attempt ends once").Subject;
        end.Should().StartWith(endStart, "the end names the step that was lost");
        owner.Should().NotContain(line => line.StartsWith("startup owner online ", StringComparison.Ordinal));
        _startupLines.Should().NotContain(line => line.StartsWith("startup event=ready", StringComparison.Ordinal) || line.StartsWith("startup event=thump", StringComparison.Ordinal));
        diagnosticsStarts.Should().Be(0, "the diagnostics run starts only from the thump");
        host.Window.Presented.Should().OnlyContain(presented => presented.Look.Jitter == 0, "no online frame is drawn");
    }
}
