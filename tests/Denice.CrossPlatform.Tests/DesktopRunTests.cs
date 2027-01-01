// Copyright (c) Denice.ai. All rights reserved.

using System.Drawing;
using System.Globalization;
using System.Runtime.InteropServices;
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
using FluentAssertions.Execution;
using Microsoft.Extensions.Time.Testing;
using SkiaSharp;
using Xilium.CefGlue;
using Xunit;
using Xunit.Abstractions;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The one desktop run loop and its frames against a fake OS host and window, off the main thread, on every OS: start and
/// stop order, 60 Hz frame gating, the ten-second browser close, retention after a browser that did not close, graphics
/// failures captured in Chromium's callbacks and rethrown, the layout the window draws (the orb as the main camera zooms it), the frames' route into the shared
/// recording pipeline, the boot show's end on the start's timeline, the exit code, and the one statistics sentence. Each
/// test begins its own fake host's layer (<see cref="FakeDesktopHost.Begin"/>).
/// </summary>
public sealed partial class DesktopRunTests : IDisposable
{
    private const string Recording = "out.mp4";
    private const nint PageTexture = 0x1000;
    private const nint PopupTexture = 0x2000;

    // The loss in the cancellation test comes after the finish is planned and before the hit, which lands at the latest at
    // the show's latest jitter for a start proven at once.
    private const double LossAt = 3.0;
    private const double TheShowsLatestJitter = 7.0;

    // The late turn measured on an Intel machine: the last frame drawn 385 ms before the hit's scheduled frame, and the next
    // after a 689 ms gap.
    private const long LateTurnLastFrameBeforeHitMs = 385;
    private const long LateTurnGapMs = 689;
    private static readonly Uri StartupPage = new("data:text/html,startup");

    // The deadline injected for the frozen turn in place of production's 45 seconds: after the hit's scheduled frame, before
    // the window closes.
    private static readonly TimeSpan FrozenTurnDeadline = TimeSpan.FromSeconds(6);
    private readonly PacingClock _clock = new();
    private readonly IApplicationSession _session = FixedApplicationSession.Create(StartupPage);
    private readonly List<string> _startupLines = [];
    private readonly ITestOutputHelper _output;
    private readonly long _zero;
    private IStartupTimeline? _timeline;

    public DesktopRunTests(ITestOutputHelper output)
    {
        _output = output;
        _zero = _clock.GetTimestamp();
    }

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
    [InlineData((int)FakeLeadInPage.Playing.Silent, 0, false)]
    [InlineData((int)FakeLeadInPage.Playing.Silent, 0, true)]
    [InlineData((int)FakeLeadInPage.Playing.Interrupted, 0, false)]
    [InlineData((int)FakeLeadInPage.Playing.Interrupted, 0, true)]
    [InlineData((int)FakeLeadInPage.Playing.Exactly, 24_000, false)]
    [InlineData((int)FakeLeadInPage.Playing.Exactly, 24_000, true)]
    public void ABrowserLeadThatIsSilentInterruptedOrLate_WithTheHostOutputHealthy_NeverGoesOnline(int plays, int lateFrames, bool reducedMotion)
    {
        // Every step but the browser's audio is proven and the mixer runs: only the page's lead fails, muted, cut off partway,
        // or half a second later than its bound allows, with the OS's Reduce Motion off (the faster mode) or on (the base design).
        // The registration permits no step to start degraded, so the browser audio step is as mandatory as any other.
        int diagnosticsStarts = 0;
        using var host = ProvenRun((FakeLeadInPage.Playing)plays, lateFrames, mixerRuns: true, reducedMotion, () => diagnosticsStarts++, strict: true);

        host.Motion.Reads.Should().Be(1, "the run read the OS's Reduce Motion setting");
        string[] owner = OwnerLines(host);
        string command = owner.Should().ContainSingle(line => line.StartsWith("startup owner lead state=commanded ", StringComparison.Ordinal), "the page was commanded to play the lead once").Subject;
        string loss = owner.Should().ContainSingle(line => line.Contains(" cause=", StringComparison.Ordinal), "the attempt fails once").Subject;
        string planned = owner.Should().ContainSingle(line => line.StartsWith("startup owner finish state=planned ", StringComparison.Ordinal)).Subject;
        loss.Should().StartWith("startup owner attempt=1 state=lost cause=", "the attempt is lost, not refused at the hit").And.Contain(" step=\"browser audio\" ", "the loss names the browser audio step");

        // On the run's clock: the owner's lines are written on it, and the hit's planned sample is put on it as the owner puts
        // the committed boundary's moment (ReportOnline).
        long commandedMs = OwnerMilliseconds(command);
        long lostMs = OwnerMilliseconds(loss);
        long hitMs = RunMillisecondsAtFrame(PlannedHitFrame(host));
        _output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"run clock: lead commanded at {commandedMs} ms, attempt lost at {lostMs} ms, hit planned at {hitMs} ms"));
        lostMs.Should().BeGreaterThan(commandedMs, "the lead fails after it was commanded");
        lostMs.Should().BeLessThan(hitMs, "the attempt is lost strictly before the hit's planned sample");
        FakeDesktopWindow.Presentation first = host.Window.Presented[0];
        first.Seconds.Should().Be(0, "the run's first frame is drawn at its start");
        first.Faster.Should().BeFalse("the first frame is drawn before the run applies the setting, in the base design");
        FakeDesktopWindow.Presentation[] applied = [.. host.Window.Presented.Skip(1)];
        _ = applied.Should().Contain(presented => presented.Seconds >= OwnerNumber(planned, "lead-at"), "frames were drawn from the lead's planned start")
            .And.Contain(presented => presented.Seconds >= OwnerNumber(planned, "jitter-at"), "and on past the hit's planned moment, which the failed lead never reached");
        applied.Should().OnlyContain(presented => presented.Faster == !reducedMotion, "once the setting applies, every frame is drawn in the mode it chose");
        owner.Should().NotContain(line => line.StartsWith("startup owner retry ", StringComparison.Ordinal), "only an output skip in the lead is retried");
        owner.Should().NotContain(line => line.StartsWith("startup owner online ", StringComparison.Ordinal), "the start never commits");
        diagnosticsStarts.Should().Be(0, "the diagnostics run starts only from the thump");
        _startupLines.Should().NotContain(line => line.StartsWith("startup event=thump", StringComparison.Ordinal) || line.StartsWith("startup event=ready", StringComparison.Ordinal), "the warm-up was never proven, so the start never ends");
        host.Window.Presented.Should().OnlyContain(presented => presented.Look.Jitter == 0, "no thump is shown for a start that did not commit");
        host.LeadPage.Calls.Should().Equal(["prepare", "start", "release"], "the page is asked once, and the lost attempt releases it");
        host.SilentFrom(TheShowsLatestJitter).Should().BeTrue("no hit, and nothing of the lead, is heard after the attempt was lost");
        FakeDesktopHost.MixedSpan hit = PlannedHit(host);
        hit.Left.AsSpan().IndexOfAnyExcept(0f).Should().Be(-1, "nothing is heard in the left channel from the hit's planned sample through its end");
        hit.Right.AsSpan().IndexOfAnyExcept(0f).Should().Be(-1, "nothing is heard in the right channel from the hit's planned sample through its end");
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
        // The registration permits no step to start degraded, and the window closes long before the deadline.
        using var host = FakeDesktopHost.BeginStrict(_clock);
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
        online.Should().Contain(" waited-for-turn=false waited-through-frame=none ", "a start that never waited names no wait");
        OwnerNumber(online, "scheduled-frame").Should().Be(OwnerNumber(online, "boundary-frame"), "the hit is released at its scheduled frame");

        // The positive control for the failed leads' check: the same span, in a start that committed, holds the whole hit.
        WholeHit(PlannedHit(host));
    }

    [Fact]
    public void FramesStalledFromTheFinishsPlanThroughTheHitsCycle_RefuseTheBoundary_NamingTheFinalAnimation_AndTheStartStaysOffline()
    {
        // The frames never draw again after the finish is planned: the hit waits, silent, for a frame of the finished turn
        // that never comes, through a deadline injected for the test in place of production's 45 seconds.
        int diagnosticsStarts = 0;
        using var host = FakeDesktopHost.Begin(_clock);
        host.StartupLimit = FrozenTurnDeadline;
        _timeline = new StartupTimeline(_zero, _startupLines.Add, () => { }, () => diagnosticsStarts++);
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
        diagnosticsStarts.Should().Be(0, "the diagnostics run starts only from the thump");

        // The hit was scheduled inside the deadline, the attempt ended after it, and nothing of the hit was ever heard.
        long scheduled = PlannedHitFrame(host);
        long scheduledMs = RunMillisecondsAtFrame(scheduled);
        scheduledMs.Should().BeLessThan((long)FrozenTurnDeadline.TotalMilliseconds, "the scheduled hit lies inside the deadline, so the wait for the turn is what the deadline ends");
        OwnerMilliseconds(end).Should().BeGreaterThanOrEqualTo(scheduledMs, "the hit waits for the finished turn past its scheduled frame rather than refusing there");
        Silent(host.MixedOver(scheduled, (int)(host.RenderedThrough - scheduled)), "no frame of the hit is heard while the turn is never shown");
    }

    // A late turn, as measured on an Intel machine: the last frame was drawn 385 ms before the hit's scheduled frame, and the
    // next 689 ms later, 304 ms after it, with the lead Proven throughout. The hit waits, silent, through the gap; it is
    // released by the existing commit, in the later mixer cycle after a frame of the finished turn is shown: one attempt, one
    // THUMP, one Online and one diagnostics run at the actual transition, the whole hit once, and no retry.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ATurnShownLateAfterTheHitsScheduledFrame_ReleasesTheWholeHitOnceAtTheLaterCycle_SilentUntilThen(bool reducedMotion)
    {
        using var host = FakeDesktopHost.Begin(_clock);
        LateTurn turn = RunALateTurn(host, reducedMotion);
        int diagnosticsStarts = turn.DiagnosticsStarts;
        long callbackMs = turn.CallbackMs;

        string[] owner = OwnerLines(host);
        long scheduled = PlannedHitFrame(host);
        long resumedMs = RunMillisecondsAtFrame(scheduled) - LateTurnLastFrameBeforeHitMs + LateTurnGapMs;
        string online = owner.Should().ContainSingle(line => line.StartsWith("startup owner online ", StringComparison.Ordinal), "the start goes online once").Subject;
        online.Should().StartWith("startup owner online attempt=1 ", "the late turn is waited for in the same attempt, never retried");
        online.Should().Contain(" animation-turn-shown=true ", "the commit came once a frame of the finished turn was on screen");
        owner.Should().NotContain(line => line.Contains(" cause=", StringComparison.Ordinal), "the late turn ends no attempt");
        host.LeadPage.Executions.Should().NotBeEmpty().And.OnlyContain(execution => execution == host.LeadPage.Executions[0], "the one attempt keeps its page execution");

        // The actual release, read from the commit: after the scheduled frame, and no earlier than the frames resumed.
        long released = (long)OwnerNumber(online, "boundary-frame");
        long transition = (long)OwnerNumber(online, "transition-ms");
        released.Should().BeGreaterThan(scheduled, "the hit is released in a later mixer cycle than its scheduled one");
        online.Should().Contain(" waited-for-turn=true ", "the scheduled cycle held the hit for the late turn");
        OwnerNumber(online, "scheduled-frame").Should().Be(scheduled, "the coordinator names the hit's scheduled frame");
        OwnerNumber(online, "waited-through-frame").Should().Be(released, "every cycle of the wait began where the one before it ended, and the release where the last ended");
        transition.Should().BeGreaterThanOrEqualTo(resumedMs, "the transition is the hit's actual moment, after a frame of the finished turn could reach the screen");
        _startupLines.Should().ContainSingle(line => line.StartsWith("startup event=ready ", StringComparison.Ordinal)).Which.Should().Be($"startup event=ready ms={transition}");
        _startupLines.Should().ContainSingle(line => line.StartsWith("startup event=thump ", StringComparison.Ordinal)).Which.Should().Be($"startup event=thump ms={transition}");
        OwnerMilliseconds(online).Should().BeGreaterThanOrEqualTo(transition, "the start is announced Online no earlier than its transition");
        diagnosticsStarts.Should().Be(1, "one diagnostics run, from the one THUMP");
        callbackMs.Should().BeGreaterThanOrEqualTo(transition, "the diagnostics start at the THUMP, never before it");

        // Silent from the scheduled frame to the release, the whole hit from the release, and nothing of it again after.
        Silent(host.MixedOver(scheduled, (int)(released - scheduled)), "the hit is silent until it is released");
        WholeHit(HitSpan(host, released));
        long after = released + HostSound.Inviting.Frames - HostSound.Inviting.CueFrame;
        if (host.RenderedThrough > after)
        {
            Silent(host.MixedOver(after, (int)(host.RenderedThrough - after)), "the hit plays once");
        }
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
        int diagnosticsStarts = 0;
        long callbackMs = -1;
        _timeline = new StartupTimeline(_zero, _startupLines.Add, () => { }, () =>
        {
            diagnosticsStarts++;
            callbackMs = RunMilliseconds();
        });

        // The window closes in the pass whose browser pump rendered the hit's cycle: the loop breaks before the owner's tick.
        bool committed = false;
        long committedMs = -1;
        Action render = host.Script.OnPump!;
        host.Script.OnPump = () =>
        {
            render();
            if (!committed && ServiceLookup.Get<StartupOwner>().Committed)
            {
                committed = true;
                committedMs = RunMilliseconds();
            }
        };
        long started = _clock.GetTimestamp();
        host.Window.OpenWhen = () => !committed && _clock.GetElapsedTime(started) < TimeSpan.FromSeconds(9);

        _ = Run(host, recordingPath: null);

        committed.Should().BeTrue();
        string[] owner = OwnerLines(host);
        string online = owner.Should().ContainSingle(line => line.StartsWith("startup owner online attempt=1 ", StringComparison.Ordinal), "the committed transition is still published, once").Subject;
        long transition = (long)OwnerNumber(online, "transition-ms");
        _startupLines.Should().Contain($"startup event=ready ms={transition}").And.Contain($"startup event=thump ms={transition}");

        // The close came ahead of the transition's moment; the loop's pace carried the committed start to it: one publication,
        // its diagnostics told at the THUMP, and nothing of the start cancelled or labelled lost.
        committedMs.Should().BeLessThan(transition, "the hit's cycle was rendered ahead of its moment, so the close came first");
        OwnerMilliseconds(online).Should().BeGreaterThanOrEqualTo(transition, "the start is announced Online no earlier than its transition, close or not");
        callbackMs.Should().BeGreaterThanOrEqualTo(transition, "the diagnostics start at the THUMP, never before it");
        diagnosticsStarts.Should().Be(1);
        _startupLines.Should().ContainSingle(line => line.StartsWith("startup event=ready ", StringComparison.Ordinal));
        _startupLines.Should().ContainSingle(line => line.StartsWith("startup event=thump ", StringComparison.Ordinal));
        owner.Should().NotContain(line => line.Contains(" cause=", StringComparison.Ordinal), "a close after the commit ends no attempt");
        online.Should().Contain(" lead-status=Proven ").And.NotContain("not proven", "the lead is published with the proof it committed with");
    }

    [Fact]
    public void ARunEndingBeforeTheHitsCycleIsRendered_EndsAtOnceAndSilently_AndNoLaterCycleCommitsOrPlaysTheHit()
    {
        // Deadline 6 s injected for the test, the page's Web Audio never answering: the deadline's finish is planned at 3.187 s
        // for a 6 s handoff. The window closes in the pass after that plan, long before the mixer renders the hit's cycle, so
        // the close decides the start: no line, no wait for the handoff, and the output rendered on past the hit commits
        // nothing and plays nothing.
        int diagnosticsStarts = 0;
        long closedMs = -1;
        using FakeDesktopHost host = DeadlineRun(
            TimeSpan.FromSeconds(6),
            TimeSpan.FromSeconds(1),
            TimeSpan.FromSeconds(9),
            configure: static host => host.LeadPage.Answers = false,
            eachPump: host =>
            {
                if (closedMs < 0 && OwnerLines(host).Any(line => line.StartsWith("startup owner finish state=planned kind=deadline ", StringComparison.Ordinal)))
                {
                    closedMs = RunMilliseconds();
                    host.Window.OpenWhen = static () => false;
                }
            },
            diagnostics: () => diagnosticsStarts++);
        long endedMs = RunMilliseconds();

        string[] owner = OwnerLines(host);
        string plan = owner.Should().ContainSingle(line => line.StartsWith("startup owner finish state=planned kind=deadline ", StringComparison.Ordinal)).Subject;
        long handoffMs = (long)OwnerNumber(plan, "handoff-ms");
        long hitFrame = (long)OwnerNumber(plan, "handoff-frame");
        closedMs.Should().BeLessThan(handoffMs);
        endedMs.Should().BeLessThan(handoffMs, "a close before the commit waits for nothing");
        owner.Should().NotContain(line => line.StartsWith("startup owner online ", StringComparison.Ordinal));
        owner.Should().NotContain(line => line.Contains(" cause=", StringComparison.Ordinal), "the close ends the start silently");
        _startupLines.Should().NotContain(line => line.StartsWith("startup event=ready ", StringComparison.Ordinal) || line.StartsWith("startup event=thump ", StringComparison.Ordinal));
        diagnosticsStarts.Should().Be(0);

        FakeDesktopHost.MixedSpan after = host.MixedOver(hitFrame - 480, 480 * 8);
        ServiceLookup.Get<StartupOwner>().Committed.Should().BeFalse("the close marked every step lost, so the hit's cycle cannot commit after it");
        after.Left.AsSpan().IndexOfAnyExcept(0f).Should().Be(-1, "no hit is played for a start the close ended");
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
        EndedOfflineNaming(host, end, diagnosticsStarts, "Denice Audio didn’t respond.", "Denice — Audio output didn’t respond");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ALeadPageCallThatFails_LosesBrowserAudioByName_AndNoOnlineThumpOrDiagnosticsStartFollows(bool startFails)
    {
        // The page refuses its prepare call, or, with the lead prepared and planned, its start call: the page call's failure
        // is the browser audio step's loss. The registration permits no step to start degraded.
        using var host = FakeDesktopHost.BeginStrict(_clock);
        host.Script.Ready = true;
        host.LeadPage.PrepareFails = !startFails;
        host.LeadPage.StartFails = startFails;
        FakeDesktopHost.ReportPartsUp();
        host.Window.OnPump = _ => Frames(host).OnAcceleratedFrame(new FakeFrame(PageTexture), CefColorType.Bgra8888, 1024, 768, 0, 0, 0, 0, popup: false);
        int diagnosticsStarts = 0;
        _timeline = new StartupTimeline(_zero, _startupLines.Add, () => { }, () => diagnosticsStarts++);
        CloseWindowAfter(host, TimeSpan.FromSeconds(9));

        _ = Run(host, recordingPath: null);

        EndedOfflineNaming(host, "startup owner attempt=1 state=lost cause=lost-step step=\"browser audio\" lead=", diagnosticsStarts, null, null);
        string[] calls = startFails ? ["prepare", "start", "release"] : ["prepare", "release"];
        host.LeadPage.Calls.Should().Equal(calls);
    }

    [Theory]
    [InlineData(false, 48_000)]
    [InlineData(true, 48_000)]
    [InlineData(false, 108_000)]
    public void AFirstAttemptsLeadThatTheOutputSkipped_EndsNamingTheSkip_AndOneMoreAttemptWithFreshEvidenceGoesOnlineOnce(bool reducedMotion, int skipAt)
    {
        // The output skips 2,608 frames (the osx-x64 runner's desktop loss) once, while the first attempt's lead plays: in
        // its middle, or near its end, so the jump also crosses the hit's cycle and the boundary is refused in that callback.
        int diagnosticsStarts = 0;
        using FakeDesktopHost host = SkippedRun(skippedAttempts: 1, skipAt, reducedMotion, () => diagnosticsStarts++);

        string[] owner = OwnerLines(host);
        string end = owner.Should().ContainSingle(line => line.Contains(" cause=", StringComparison.Ordinal), "only the first attempt ends").Subject;
        end.Should().MatchRegex("^startup owner attempt=1 state=(lost|refused) cause=[a-z-]+ step=\"(browser audio|the final boundary)\" lead=Misaligned ", "the end names the skipped lead as its cause");
        owner.Should().ContainSingle(line => line.StartsWith("startup owner retry attempt=2 after=\"browser audio\" lead=Misaligned ", StringComparison.Ordinal));
        string online = owner.Should().ContainSingle(line => line.StartsWith("startup owner online ", StringComparison.Ordinal)).Which;
        online.Should().StartWith("startup owner online attempt=2 ", "the second attempt, with its own evidence, is the one that commits");
        foreach (string part in StatusStep.Parts)
        {
            // Each part is proven by the second observation its source made, after the second attempt asked for it: not by the
            // first attempt's, though the part stayed Up throughout.
            online.Should().Contain($"{part}: {part} observation 2", "the retry asks each source for fresh evidence");
        }

        _startupLines.Count(line => line.StartsWith("startup event=ready", StringComparison.Ordinal)).Should().Be(1);
        _startupLines.Count(line => line.StartsWith("startup event=thump", StringComparison.Ordinal)).Should().Be(1, "the THUMP ends the start once");
        diagnosticsStarts.Should().Be(1);
        host.LeadPage.Calls.Should().Equal(["prepare", "start", "release", "prepare", "start", "release"], "the first attempt's page execution is released when it ends, and the second's only when the run ends");
        EachAttemptsOwnPageExecution(host);
    }

    [Fact]
    public void AnOutputSkipAfterTheThump_RetriesNothing_AndTheStartStaysOnlineOnce()
    {
        int diagnosticsStarts = 0;
        using FakeDesktopHost host = SkippedRun(skippedAttempts: 0, skipAt: 0, reducedMotion: false, () => diagnosticsStarts++, afterThump: true);

        host.SkippedAfterThump.Should().BeTrue("the output skipped once the online orb was shown");
        string[] owner = OwnerLines(host);
        owner.Should().ContainSingle(line => line.StartsWith("startup owner online ", StringComparison.Ordinal)).Which.Should().StartWith("startup owner online attempt=1 ");
        owner.Should().NotContain(line => line.StartsWith("startup owner retry ", StringComparison.Ordinal), "the THUMP ends the start: nothing is retried after it");
        owner.Should().NotContain(line => line.Contains(" cause=", StringComparison.Ordinal), "no attempt ends after the THUMP");
        _startupLines.Count(line => line.StartsWith("startup event=thump", StringComparison.Ordinal)).Should().Be(1);
        diagnosticsStarts.Should().Be(1);
        host.LeadPage.Calls.Should().Equal(["prepare", "start", "release"], "one attempt, its page execution released when the run ends");
    }

    [Fact]
    public void ASecondAttemptsLeadThatTheOutputAlsoSkipped_EndsItNamingTheSkip_AndTheStartStaysOfflineWithNoThirdAttempt()
    {
        // The registration permits no step to start degraded, so nothing goes on without the page's Web Audio.
        int diagnosticsStarts = 0;
        using FakeDesktopHost host = SkippedRun(skippedAttempts: 2, skipAt: 48_000, reducedMotion: false, () => diagnosticsStarts++, strict: true);

        string[] owner = OwnerLines(host);
        string[] ends = [.. owner.Where(line => line.Contains(" cause=", StringComparison.Ordinal))];
        ends.Should().HaveCount(2, "each attempt ends once, and there is no third");
        ends[0].Should().StartWith("startup owner attempt=1 state=lost cause=lost-step step=\"browser audio\" lead=Misaligned ");
        ends[1].Should().StartWith("startup owner attempt=2 state=lost cause=lost-step step=\"browser audio\" lead=Misaligned ", "the cause stays named");
        owner.Count(line => line.StartsWith("startup owner retry ", StringComparison.Ordinal)).Should().Be(1);
        owner.Should().NotContain(line => line.StartsWith("startup owner online ", StringComparison.Ordinal));
        _startupLines.Should().NotContain(line => line.StartsWith("startup event=ready", StringComparison.Ordinal) || line.StartsWith("startup event=thump", StringComparison.Ordinal));
        diagnosticsStarts.Should().Be(0);
        host.Window.Presented.Should().OnlyContain(presented => presented.Look.Jitter == 0, "no thump is shown");
        host.LeadPage.Calls.Should().Equal(["prepare", "start", "release", "prepare", "start", "release"], "each attempt's page execution is released when it ends");
        EachAttemptsOwnPageExecution(host);
        host.SilentFrom(TheShowsLatestJitter * 2).Should().BeTrue("no hit, and nothing of either lead, is heard after the second attempt was lost");
    }

    [Fact]
    public void TheProductionPlan_HasEveryStepTheStartNeeds_WithItsStatusSourcesBound_AndWithoutOrWithAnImpostorOfAnyOneTheOwnerNamesIt()
    {
        // The steps production registers, read as each attempt reads them; then the same less each step, and with a step of
        // another type in each one's name.
        using TestLayer layer = TestLookup.Begin(Unfaked.Fail).Register(Denice.Desktop.Startup.Registration.Register);
        IReadOnlyList<IStartupStep> plan = ServiceLookup.All<IStartupStep>();

        StartupOwner.Missing(plan).Should().BeNull("production's plan has every step the start needs");
        string[] checkedParts = [.. StatusStep.Parts, BrowserAudioStep.Part, MixerOutputStep.Part];
        checkedParts.Should().OnlyHaveUniqueItems().And.BeEquivalentTo(IStatus.Parts, "each status part has one check: a status step, or its own audio step");
        FluentActions.Invoking(static () => new StatusStep(IStatus.WebEngineAudio)).Should().Throw<ArgumentException>("Web Audio's one check is the browser audio step");
        FluentActions.Invoking(static () => new StatusStep(IStatus.DeniceAudio)).Should().Throw<ArgumentException>("Denice Audio's one check is the mixer output step");
        string[] needed = [.. StatusStep.Parts, BrowserAudioStep.StepName, MixerOutputStep.StepName];
        plan.Select(static step => step.Name).Should().BeEquivalentTo(needed);
        plan.OfType<StatusStep>().ToDictionary(static step => step.Name, static step => step.Source, StringComparer.Ordinal).Should().Equal(
            new Dictionary<string, Type?>(StringComparer.Ordinal)
            {
                [IStatus.WebEngineGraphics] = typeof(GraphicsEvidence),
                [IStatus.WebServerApplication] = typeof(ServerEvidence),
                [IStatus.WebEnginePage] = typeof(PageEvidence),
            },
            "each status part is bound to its own evidence source, none interchanged");
        plan.OfType<StatusStep>().Should().OnlyContain(step => string.Equals(step.Proof, "unproven", StringComparison.Ordinal), "each status step is bound to its evidence source; an unbound one would take a bare Up");
        foreach (IStartupStep step in plan)
        {
            string lacking = $"the '{step.Name}' step";
            StartupOwner.Missing([.. plan.Where(other => !ReferenceEquals(other, step))]).Should().Be(lacking, "a plan without it could never prove the start");
            StartupOwner.Missing([.. plan.Select(other => ReferenceEquals(other, step) ? new Impostor(step.Name) : other)]).Should().Be(lacking, "only the step's own type proves it");
        }

        foreach (string part in StatusStep.Parts)
        {
            StartupOwner.Missing([.. plan.Select(other => string.Equals(other.Name, part, StringComparison.Ordinal) ? new StatusStep(part) : other)])
                .Should().Be($"an evidence source for the '{part}' step", "a status step with no source would be proven by a bare Up");
        }
    }

    [Fact]
    public void TheProductionPlan_PermitsOnlyTheBrowserAudioStepToStartDegraded_ThroughItsRegistration()
    {
        using TestLayer layer = TestLookup.Begin(Unfaked.Fail).Register(Denice.Desktop.Startup.Registration.Register);
        IReadOnlyList<IStartupStep> plan = ServiceLookup.All<IStartupStep>();

        StartupCoordinator.DegradedPermission permission = ServiceLookup.All<StartupCoordinator.DegradedPermission>().Should().ContainSingle("production permits one step to start degraded").Subject;
        permission.Step.Should().Be<BrowserAudioStep>("the permission names the browser audio step's type");
        plan.Should().ContainSingle(step => step.GetType() == permission.Step, "exactly one step of the plan is of that type, so no mandatory step, the mixer output among them, may start degraded");
    }

    [Theory]
    [InlineData(IStatus.WebEngineGraphics, false)]
    [InlineData(IStatus.WebServerApplication, false)]
    [InlineData(IStatus.WebEnginePage, false)]
    [InlineData(BrowserAudioStep.StepName, false)]
    [InlineData(MixerOutputStep.StepName, false)]
    [InlineData(IStatus.WebEngineGraphics, true)]
    [InlineData(IStatus.WebServerApplication, true)]
    [InlineData(IStatus.WebEnginePage, true)]
    public void ARunWhosePlanLacksAStepOrAnEvidenceSourceTheStartNeeds_FailsNamingIt_BeforeTheWindowOpens(string step, bool unbound)
    {
        // The plan leaves the step out, or keeps a status part's step with no evidence source.
        using var host = unbound ? FakeDesktopHost.BeginUnbound(_clock, step) : FakeDesktopHost.Begin(_clock, step);
        host.Script.Ready = true;
        FakeDesktopHost.ReportPartsUp();
        CloseWindowAfter(host, TimeSpan.FromSeconds(8));

        Action run = () => Run(host, recordingPath: null);

        // The owner refuses the plan as it is made, when the start's timeline first follows the online event: the lookup
        // reports its factory's refusal, naming what the plan lacks, before the window opens.
        string lacking = unbound ? $"an evidence source for the '{step}' step" : $"the '{step}' step";
        run.Should().Throw<ServiceRegistrationException>().WithInnerException<InvalidOperationException>().WithMessage($"The start's plan lacks {lacking}*");
        host.LeadPage.Calls.Should().BeEmpty("the plan is refused before the page prepares or plays the lead");
        _startupLines.Should().Equal(["startup event=main ms=0"], "the start ends at its first line, before any frame, ready or thump");
        host.Window.Presented.Should().BeEmpty("the plan is refused before the window opens, so no screen is left blank");
    }

    [Fact]
    public void AStartStillWaitingWhenItsLimitPasses_EndsOnceNamingTheCheckItLacked_AndStaysOffline()
    {
        // A deadline injected for the test in place of production's 45 seconds, with no permission to start degraded: the
        // deadline cancels the attempt.
        int diagnosticsStarts = 0;
        _timeline = new StartupTimeline(_zero, _startupLines.Add, () => { }, () => diagnosticsStarts++);
        using var host = FakeDesktopHost.BeginStrict(_clock);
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
        OwnerMilliseconds(ends[0]).Should().BeGreaterThanOrEqualTo(2000, "the deadline counts from the run clock's zero");
        string[] waits = [.. owner.Take(Array.IndexOf(owner, ends[0])).Where(line => line.StartsWith("startup owner waiting=", StringComparison.Ordinal))];
        waits.Should().NotBeEmpty("the start writes what it waits for before it ends");
        waits[^1].Should().StartWith("startup owner waiting=\"browser audio\" ms=", "while the page leaves the prepare unanswered, the start names the check it waits for");
        OwnerMilliseconds(waits[^1]).Should().BeLessThan(2000, "it is named before the limit passes");
        owner.Should().Contain(line => line.StartsWith("startup owner lead state=preparing ", StringComparison.Ordinal), "the page was asked to prepare the lead");
        owner.Should().NotContain(line => line.StartsWith("startup owner online ", StringComparison.Ordinal), "a start that timed out stays offline");
        _startupLines.Should().NotContain(line => line.StartsWith("startup event=thump", StringComparison.Ordinal));
        host.LeadPage.Calls.Should().Equal(["prepare", "release"], "the timed-out attempt released the page's lead, and no other attempt began");
        owner.Should().NotContain(line => line.StartsWith("startup owner retry ", StringComparison.Ordinal), "only an output skip in the lead is retried");
        diagnosticsStarts.Should().Be(0, "the diagnostics run starts only from the thump");
        host.Window.Presented.Should().OnlyContain(presented => presented.Look.Jitter == 0);
    }

    [Fact]
    public void AStartCommittedBeforeItsLimit_StaysOnline_AndTheLimitPassingLaterEndsNothing()
    {
        // A deadline injected for the test in place of production's 45 seconds. It passes after the commit, while the run goes on.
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
        OwnerLines(host).Should().ContainSingle(line => line.StartsWith("startup owner online ", StringComparison.Ordinal)).Which.Should().StartWith("startup owner online attempt=1 ");
        OwnerLines(host).Should().NotContain(line => line.StartsWith("startup owner retry ", StringComparison.Ordinal), "a monitored Down restarts nothing");
        host.LeadPage.Calls.Count(call => string.Equals(call, "prepare", StringComparison.Ordinal)).Should().Be(1, "one attempt");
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

    [Theory]
    [InlineData(1_000, 5.0, 6_000)]
    [InlineData(1_100, 5.0, 6_100)]
    public void AStartWhoseWebAudioNeverPrepares_GoesOnlineDegradedAtTheFirstSharedKeyframeAtOrAfterItsDeadline_WithItsThump(int originDelayMs, double jitterAt, long handoffMs)
    {
        // A deadline of 6 s injected for the test in place of production's 45; the frame clock's origin lies 1 s after the
        // run's zero, so the deadline falls on a shared keyframe of the frame clock (5 s on it), or 1.1 s after, so it falls
        // between two (4.9 s) and the next one (5 s) is the finish's. The page never answers its prepare call.
        int diagnosticsStarts = 0;
        using FakeDesktopHost host = DeadlineRun(TimeSpan.FromSeconds(6), TimeSpan.FromMilliseconds(originDelayMs), TimeSpan.FromSeconds(9), configure: static host => host.LeadPage.Answers = false, diagnostics: () => diagnosticsStarts++);

        string[] owner = OwnerLines(host);
        string planned = owner.Should().ContainSingle(line => line.StartsWith("startup owner finish state=planned kind=deadline ", StringComparison.Ordinal), "the deadline's finish is planned once, in advance").Subject;
        owner.Should().NotContain(line => line.StartsWith("startup owner finish state=planned lead-at=", StringComparison.Ordinal), "no lead of the start's own was planned before it");
        OwnerNumber(planned, "deadline-ms").Should().Be(6_000);
        OwnerNumber(planned, "deadline-at").Should().BeApproximately((6_000 - originDelayMs) / 1_000.0, 1e-6, "the deadline on the frame clock, whose origin lies that long after the run's zero");
        OwnerNumber(planned, "jitter-at").Should().BeApproximately(jitterAt, 0.0005, "the jitter lands on the first shared keyframe at or after the deadline");
        OwnerNumber(planned, "handoff-ms").Should().Be(handoffMs, "the hit's handoff, on the run's clock as the online line reads it, is at or after the deadline and no later than the keyframe's frame");
        planned.Should().Contain(" lead=planned ", "the attempt could still have played a lead had the page prepared in time");
        OwnerMilliseconds(planned).Should().BeLessThan(handoffMs - 2_280 - 200, "the finish is planned before the lead and its arrival bound");
        owner.Should().ContainSingle(line => line.StartsWith("startup owner web-audio ", StringComparison.Ordinal))
            .Which.Should().StartWith("startup owner web-audio attempt=1 state=lost reason=lost-step lead=Missing then=deadline ", "the lead did not arrive, which changes nothing under the deadline's boundary");
        string online = owner.Should().ContainSingle(line => line.StartsWith("startup owner online attempt=1 ", StringComparison.Ordinal)).Subject;
        OwnerNumber(online, "transition-ms").Should().Be(handoffMs);
        online.Should().NotContain(" degraded=", "the online line keeps its established shape").And.Contain("browser audio: unproven: the browser's static and hum did not arrive in time;", "the evidence names the step that went online unproven and why");
        owner.Should().NotContain(line => line.Contains(" cause=", StringComparison.Ordinal), "nothing ends a start that went online");
        _startupLines.Should().ContainSingle(line => line.StartsWith("startup event=thump ", StringComparison.Ordinal)).Which.Should().Be($"startup event=thump ms={handoffMs}");
        diagnosticsStarts.Should().Be(1, "the diagnostics run starts from the THUMP");
        host.LeadPage.Calls.Should().Equal(["prepare", "release"], "the page never prepared, so it was never asked to play");
        WholeHit(HitSpan(host, (long)OwnerNumber(planned, "handoff-frame")));
    }

    [Fact]
    public void TheProductionDeadline_Is45SecondsOnTheRunsClock_AndADegradedStartGoesOnlineAtTheFirstSharedKeyframeAtOrAfterIt()
    {
        // Production's own deadline, and a frame clock whose origin lies 1.234 s after the run's zero: 45 s falls at 43.766 s
        // on the frame clock, between two shared keyframes, and the next one, 44 s, is the finish's: 45.234 s on the run's clock.
        int diagnosticsStarts = 0;
        using FakeDesktopHost host = DeadlineRun(deadline: null, TimeSpan.FromMilliseconds(1_234), TimeSpan.FromSeconds(47), configure: static host => host.LeadPage.Answers = false, diagnostics: () => diagnosticsStarts++);

        string[] owner = OwnerLines(host);
        string planned = owner.Should().ContainSingle(line => line.StartsWith("startup owner finish state=planned kind=deadline ", StringComparison.Ordinal)).Subject;
        OwnerNumber(planned, "deadline-ms").Should().Be(45_000);
        OwnerNumber(planned, "deadline-at").Should().BeApproximately(43.766, 1e-6);
        OwnerNumber(planned, "jitter-at").Should().BeApproximately(44.0, 0.0005);
        OwnerNumber(planned, "handoff-ms").Should().Be(45_234);
        string online = owner.Should().ContainSingle(line => line.StartsWith("startup owner online attempt=1 ", StringComparison.Ordinal)).Subject;
        OwnerNumber(online, "transition-ms").Should().Be(45_234);
        online.Should().NotContain(" degraded=", "the online line keeps its established shape").And.Contain("browser audio: unproven: the browser's static and hum did not arrive in time;", "the evidence names the step that went online unproven and why");
        diagnosticsStarts.Should().Be(1);
    }

    [Theory]
    [InlineData(3_300, true)]
    [InlineData(3_800, false)]
    public void APagePreparedOnlyAfterTheDeadlinesFinishWasPlanned_PlaysTheWholeLeadIfInTime_ElseTheStartGoesOnlineWithoutIt(int answeredAtMs, bool inTime)
    {
        // Deadline 6 s, frame clock from 1 s: the finish is planned at about 3.19 s on the run's clock and its lead is due at
        // 3.72 s, commanded from 3.52 s. The page answers its prepare call at 3.3 s, in time to play the whole lead, which
        // counts as fully as a lead planned early; or at 3.8 s, after the lead was due, when it can no longer play it whole.
        int diagnosticsStarts = 0;
        bool answered = false;
        using FakeDesktopHost host = DeadlineRun(
            TimeSpan.FromSeconds(6),
            TimeSpan.FromSeconds(1),
            TimeSpan.FromSeconds(9),
            configure: static host => host.LeadPage.Answers = false,
            eachPump: host => answered = answered || (RunMilliseconds() >= answeredAtMs && host.LeadPage.AnswerLate()),
            diagnostics: () => diagnosticsStarts++);

        answered.Should().BeTrue();
        string[] owner = OwnerLines(host);
        string planned = owner.Should().ContainSingle(line => line.StartsWith("startup owner finish state=planned kind=deadline ", StringComparison.Ordinal)).Subject;
        OwnerMilliseconds(planned).Should().BeLessThan(answeredAtMs, "the deadline's finish was planned before the page was prepared");
        string online = owner.Should().ContainSingle(line => line.StartsWith("startup owner online attempt=1 ", StringComparison.Ordinal)).Subject;
        OwnerNumber(online, "transition-ms").Should().Be(6_000);
        owner.Should().NotContain(line => line.Contains(" cause=", StringComparison.Ordinal));
        _startupLines.Should().ContainSingle(line => line.StartsWith("startup event=thump ", StringComparison.Ordinal));
        diagnosticsStarts.Should().Be(1);
        if (inTime)
        {
            owner.Should().ContainSingle(line => line.StartsWith("startup owner lead state=commanded ", StringComparison.Ordinal));
            online.Should().Contain(" lead-status=Proven ").And.NotContain("unproven", "a complete, correctly played lead counts through the final audio decision").And.NotContain(" degraded=");
            online.Should().Contain("browser audio: lead stream ");
            owner.Should().NotContain(line => line.StartsWith("startup owner web-audio ", StringComparison.Ordinal));
            host.LeadPage.Calls.Should().Equal(["prepare", "start", "release"], "the page prepared in time is asked to play the lead once, and its execution is released once");
        }
        else
        {
            owner.Should().ContainSingle(line => line.StartsWith("startup owner lead state=too-late ", StringComparison.Ordinal), "a page prepared after its lead was due is not asked to play it");
            owner.Should().NotContain(line => line.StartsWith("startup owner lead state=commanded ", StringComparison.Ordinal));
            online.Should().NotContain(" degraded=", "the online line keeps its established shape").And.Contain("browser audio: unproven", "the evidence names the step that went online unproven");
            host.LeadPage.Calls.Should().Equal(["prepare", "release"], "a page prepared too late is never asked to play the lead");
        }

        WholeHit(HitSpan(host, (long)OwnerNumber(planned, "handoff-frame")));
    }

    [Theory]
    [InlineData(200)]
    [InlineData(500)]
    [InlineData(800)]
    public void AMainLoopPassLateForTheDeadlinesPlan_StillPlansTheFirstSharedKeyframeAtOrAfterTheDeadline_OrEndsNamingTheFinalAnimationWithNoThump(int stallMs)
    {
        // Deadline 6 s, frame clock from 1 s: the first shared keyframe at or after the deadline is 5 s on the frame clock, 6 s on
        // the run's, and its lead's time (2.28 s, the complete turn's 2.25 s within it) begins at 3.72 s on the run's clock. The
        // deadline's finish is due from about 3.19 s. The main loop stalls at 3.1 s: for 200 ms or 500 ms, and its first pass
        // after the stall still plans the 6 s handoff; or for 800 ms, past 3.72 s, so the lead's time and the complete turn no
        // longer fit before it: the attempt ends naming the final animation, with no THUMP and no later handoff.
        int diagnosticsStarts = 0;
        bool stalled = false;
        using FakeDesktopHost host = DeadlineRun(
            TimeSpan.FromSeconds(6),
            TimeSpan.FromSeconds(1),
            TimeSpan.FromSeconds(9),
            configure: static host => host.LeadPage.Answers = false,
            eachPump: _ =>
            {
                if (!stalled && RunMilliseconds() >= 3_100)
                {
                    stalled = true;
                    _clock.Advance(TimeSpan.FromMilliseconds(stallMs));
                }
            },
            diagnostics: () => diagnosticsStarts++);

        string[] owner = OwnerLines(host);
        if (stallMs < 620)
        {
            string planned = owner.Should().ContainSingle(line => line.StartsWith("startup owner finish state=planned kind=deadline ", StringComparison.Ordinal)).Subject;
            OwnerMilliseconds(planned).Should().BeGreaterThanOrEqualTo(3_100 + stallMs, "the plan came in the first pass after the stall");
            OwnerNumber(planned, "first-jitter-at").Should().BeApproximately(5.0, 0.0005, "the first shared keyframe at or after the deadline");
            OwnerNumber(planned, "jitter-at").Should().BeApproximately(5.0, 0.0005);
            OwnerNumber(planned, "handoff-ms").Should().Be(6_000);
            string online = owner.Should().ContainSingle(line => line.StartsWith("startup owner online attempt=1 ", StringComparison.Ordinal)).Subject;
            OwnerNumber(online, "transition-ms").Should().Be(6_000);
            owner.Should().NotContain(line => line.StartsWith("startup owner finish state=impossible ", StringComparison.Ordinal));
            diagnosticsStarts.Should().Be(1);
            return;
        }

        owner.Should().NotContain(line => line.StartsWith("startup owner finish state=planned ", StringComparison.Ordinal), "no finish later than the first shared keyframe at or after the deadline is planned");
        owner.Should().ContainSingle(line => line.StartsWith("startup owner finish state=impossible kind=deadline ", StringComparison.Ordinal))
            .Which.Should().Contain(" first-jitter-at=5.000 jitter-at=5.333 deadline-ms=6000 needs-ms=2280 ");
        string end = owner.Should().ContainSingle(line => line.Contains(" cause=", StringComparison.Ordinal)).Subject;
        end.Should().StartWith("startup owner attempt=1 state=lost cause=timeout step=\"the final animation\" ");
        OwnerMilliseconds(end).Should().BeGreaterThanOrEqualTo(6_000, "a timeout is announced at the deadline, never before it");
        EndedOfflineNaming(host, "startup owner attempt=1 state=lost cause=timeout step=\"the final animation\" ", diagnosticsStarts, "The startup animation didn’t finish in time.", "Denice — Startup animation didn’t finish in time");
    }

    [Theory]
    [InlineData(150)]
    [InlineData(190)]
    [InlineData(200)]
    [InlineData(300)]
    public void DeniceAudioStalledAtTheDeadlinesHandoff_CommitsIfItResumesWithin200Ms_ElseEndsNamingTheStalledOutputWithNoThump(int resumedAfterMs)
    {
        // Deadline 6 s, frame clock from 1 s, the handoff at 6 s on the run's clock. Denice Audio's cycles stop at 5.9 s and
        // resume 150 ms after the handoff, or 190 ms, one pass before the limit, its late cycles on their original frames: the
        // hit's cycle commits and the start goes online, its transition the decision's moment, later than the scheduled sample.
        // Or they resume at the limit, 200 ms after it, or 300 ms after it: at 200 ms the owner names the stalled output, and
        // the resumed hit's cycle can no longer release the start or play its hit.
        int diagnosticsStarts = 0;
        using FakeDesktopHost host = DeadlineRun(
            TimeSpan.FromSeconds(6),
            TimeSpan.FromSeconds(1),
            TimeSpan.FromSeconds(9),
            configure: static host => host.LeadPage.Answers = false,
            eachPump: host =>
            {
                long now = RunMilliseconds();
                host.MixerRuns = now < 5_900 || now >= 6_000 + resumedAfterMs;
            },
            diagnostics: () => diagnosticsStarts++);

        string[] owner = OwnerLines(host);
        string planned = owner.Should().ContainSingle(line => line.StartsWith("startup owner finish state=planned kind=deadline ", StringComparison.Ordinal)).Subject;
        OwnerNumber(planned, "handoff-ms").Should().Be(6_000);
        if (resumedAfterMs < 200)
        {
            string online = owner.Should().ContainSingle(line => line.StartsWith("startup owner online attempt=1 ", StringComparison.Ordinal)).Subject;
            OwnerNumber(online, "transition-ms").Should().Be(6_000 + resumedAfterMs, "the transition is the decision, which came when the late cycle ran, after the scheduled sample");
            OwnerNumber(online, "boundary-frame").Should().Be(OwnerNumber(planned, "handoff-frame"), "the boundary keeps the scheduled sample");
            OwnerMilliseconds(online).Should().BeGreaterThanOrEqualTo(6_000 + resumedAfterMs, "the decision came when the late cycle ran");
            owner.Should().NotContain(line => line.Contains(" cause=", StringComparison.Ordinal), "a commit within the allowance ends nothing");
            _startupLines.Should().ContainSingle(line => line.StartsWith("startup event=ready ", StringComparison.Ordinal)).Which.Should().Be($"startup event=ready ms={6_000 + resumedAfterMs}");
            _startupLines.Should().ContainSingle(line => line.StartsWith("startup event=thump ", StringComparison.Ordinal)).Which.Should().Be($"startup event=thump ms={6_000 + resumedAfterMs}");
            diagnosticsStarts.Should().Be(1);
            WholeHit(HitSpan(host, (long)OwnerNumber(planned, "handoff-frame")));
            return;
        }

        // Resumed at the limit, the output's late cycle decides the boundary first, at or after its commit limit, so it is
        // refused before the owner names the stall; resumed after it, the owner names the stall first and the attempt is lost.
        string state = resumedAfterMs == 200 ? "refused" : "lost";
        string end = owner.Should().ContainSingle(line => line.Contains(" cause=", StringComparison.Ordinal)).Subject;
        end.Should().StartWith($"startup owner attempt=1 state={state} cause=output-stalled step=\"mixer output\" lead=Missing ", "the output stalled; the page's lead had already failed apart from it");
        OwnerMilliseconds(end).Should().Be(6_200, "the stall is named 200 ms after the handoff, at the limit, never after the output's late cycle");
        EndedOfflineNaming(host, $"startup owner attempt=1 state={state} cause=output-stalled ", diagnosticsStarts, "Denice Audio didn’t respond.", "Denice — Audio output didn’t respond");
        FakeDesktopHost.MixedSpan hit = HitSpan(host, (long)OwnerNumber(planned, "handoff-frame"));
        hit.Left.AsSpan().IndexOfAnyExcept(0f).Should().Be(-1, "the resumed hit's cycle plays no hit");
        hit.Right.AsSpan().IndexOfAnyExcept(0f).Should().Be(-1, "the resumed hit's cycle plays no hit");
        ServiceLookup.Get<StartupOwner>().Committed.Should().BeFalse("a callback after the limit, or after the stall was named, never revives the failed attempt");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TwoLeadsTheOutputSkipped_RetryOnce_ThenTheStartGoesOnWithoutWebAudio_OnlineDegradedAtTheDeadline_UnlessAMandatoryStepFails(bool outputFails)
    {
        // Deadline 12 s injected for the test. The output skips 2,608 frames in each attempt's lead: the first attempt ends and
        // one fresh attempt follows; the second's Web Audio failure withdraws its finish once and the start goes on without it to
        // the deadline, whose finish plays the hit alone. Or, after that finish is planned, Denice Audio's output fails too: a
        // mandatory step, which still ends the start.
        bool failed = false;
        var after = new AfterDegradedOnline(active: !outputFails);
        using FakeDesktopHost host = DeadlineRun(
            TimeSpan.FromSeconds(12),
            TimeSpan.Zero,
            TimeSpan.FromSeconds(15),
            configure: static host =>
            {
                host.SkippedFrames = 2_608;
                host.SkipAtLeadFrame = 48_000;
                host.SkippedAttempts = 2;
            },
            eachPump: host =>
            {
                if (outputFails && !failed && OwnerLines(host).Any(line => line.StartsWith("startup owner finish state=planned kind=deadline ", StringComparison.Ordinal)))
                {
                    failed = true;
                    _ = ServiceLookup.Get<MixerCore>().RecordFailure(CallbackSites.MixerRender, new InvalidOperationException("The render failed."));
                }

                after.Pump(host);
            },
            diagnostics: after.Diagnostics,
            ids: new SequencedIds());

        string[] owner = OwnerLines(host);
        owner.Should().ContainSingle(line => line.StartsWith("startup owner attempt=1 state=lost cause=lost-step step=\"browser audio\" lead=Misaligned ", StringComparison.Ordinal));
        owner.Should().ContainSingle(line => line.StartsWith("startup owner retry ", StringComparison.Ordinal)).Which.Should().StartWith("startup owner retry attempt=2 after=\"browser audio\" lead=Misaligned ");
        owner.Should().ContainSingle(line => line.StartsWith("startup owner web-audio ", StringComparison.Ordinal)).Which.Should().StartWith("startup owner web-audio attempt=2 state=lost reason=lost-step lead=Misaligned then=deadline ");
        owner.Should().ContainSingle(line => line.StartsWith("startup owner finish state=withdrawn ", StringComparison.Ordinal), "the second failure withdraws its finish once, with no loop")
            .Which.Should().StartWith("startup owner finish state=withdrawn attempt=2 without=\"browser audio\" deadline-ms=12000 ");
        string planned = owner.Should().ContainSingle(line => line.StartsWith("startup owner finish state=planned kind=deadline ", StringComparison.Ordinal)).Subject;
        planned.Should().Contain(" lead=none ", "the attempt went on without Web Audio, so the deadline's finish plays the hit alone");
        OwnerNumber(planned, "handoff-ms").Should().Be(12_000);
        host.LeadPage.Calls.Should().Equal(["prepare", "start", "release", "prepare", "start", "release"], "each attempt's page execution is released once");
        if (outputFails)
        {
            string[] ends = [.. owner.Where(line => line.Contains(" cause=", StringComparison.Ordinal))];
            ends.Should().HaveCount(2, "the first attempt's end and the second's");
            ends[1].Should().StartWith("startup owner attempt=2 state=refused cause=unproven-step step=\"mixer output\" ", "Denice Audio's output failed in the hit's cycle");
            owner.Should().NotContain(line => line.StartsWith("startup owner online ", StringComparison.Ordinal));
            _startupLines.Should().NotContain(line => line.StartsWith("startup event=thump", StringComparison.Ordinal));
            after.DiagnosticsStarts.Should().Be(0);
            return;
        }

        string online = owner.Should().ContainSingle(line => line.StartsWith("startup owner online attempt=2 ", StringComparison.Ordinal)).Subject;
        OwnerNumber(online, "transition-ms").Should().Be(12_000);
        online.Should().NotContain(" degraded=", "the online line keeps its established shape").And.Contain("browser audio: unproven", "the evidence names the step that went online unproven");
        owner.Count(line => line.Contains(" cause=", StringComparison.Ordinal)).Should().Be(1, "only the first attempt ends");
        _startupLines.Should().ContainSingle(line => line.StartsWith("startup event=thump ", StringComparison.Ordinal));
        after.DiagnosticsStarts.Should().Be(1);
        after.ShouldHaveReported(host);
    }

    [Theory]
    [InlineData("browser")]
    [InlineData("device")]
    public void AfterAHealthyOnline_ABrowserAudioFailureTakesOnlyWebAudioDown_AndAnOutputFailureOnlyDeniceAudio(string failing)
    {
        // Both audio parts are Up as the start goes online on its lead's proof. Then one failure: the browser audio
        // redirection's (a stream refused) or the output's (the device lost). Each part goes Down on its own evidence only.
        bool failed = false;
        using FakeDesktopHost host = DeadlineRun(
            null,
            TimeSpan.FromSeconds(1),
            TimeSpan.FromSeconds(9),
            configure: static host => host.LeadPage.Answers = true,
            eachPump: host =>
            {
                if (!failed && OwnerLines(host).Any(static line => line.StartsWith("startup owner online ", StringComparison.Ordinal)))
                {
                    failed = true;
                    if (string.Equals(failing, "browser", StringComparison.Ordinal))
                    {
                        _ = ServiceLookup.Get<MixerCore>().RecordFailure(CallbackSites.Redirection, new RedirectionException("Chromium opened a stream in a format the redirection cannot take."));
                    }
                    else
                    {
                        _ = ServiceLookup.Get<MixerCore>().RecordFailure(CallbackSites.MixerRender, new AudioDeviceException("The output device was lost."));
                    }
                }
            });

        failed.Should().BeTrue("the start went online");
        string down = string.Equals(failing, "browser", StringComparison.Ordinal)
            ? "webengine.audio down the browser audio redirection recorded 1 failure(s) since the start went online, last: Chromium opened a stream in a format the redirection cannot take."
            : "denice.audio down the mixer's output recorded 1 failure(s), first: The output device was lost.";
        AudioReportsOf(host).Should().Equal(["webengine.audio up", "denice.audio up", string.Join(' ', down.Split(' ').Take(2))], "each part is Up on its proof at the start, and only the failing one goes Down, once");
        host.Status.Reports.Should().Contain(down);
    }

    [Fact]
    public void AStartupFailuresMessage_IsAloneInTheLowerLeft_OverThePagesOwnStartupText_AndLeavesTheRestOfTheScene()
    {
        // The layout's compose draws a mandatory startup failure's message last, with no page frame needed: over a page that
        // fills the scene (its startup text in the lower left among it), the band there holds only the alert mark, the heading
        // and the cause on the ground, and the rest of the scene is the page as it drew it.
        SKColor page = new(0x30, 0x40, 0x50);
        var layout = new SceneLayout(new SKSizeI(SceneDrawing.Width, SceneDrawing.Height), SKRect.Create(SceneDrawing.Width, SceneDrawing.Height), new SKSizeI(SceneDrawing.Width, SceneDrawing.Height), null, new PictureSource(0, SKRect.Create(SceneDrawing.Width, SceneDrawing.Height)), null, SKRect.Empty);
        using SKSurface plain = SKSurface.Create(new SKImageInfo(SceneDrawing.Width, SceneDrawing.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
        layout.Compose(plain.Canvas, 0, new FilledPage(page));
        plain.PeekPixels().GetPixelColor(600, 708).Should().Be(page, "with no failure the page's own lower left shows");

        using SKSurface failed = SKSurface.Create(new SKImageInfo(SceneDrawing.Width, SceneDrawing.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
        (layout with { StartupFailure = "Denice Audio didn’t respond." }).Compose(failed.Canvas, 0, new FilledPage(page));
        SKPixmap pixels = failed.PeekPixels();
        pixels.GetPixelColor(600, 670).Should().Be(SceneDrawing.Ground, "the band beside the message is cleared to the ground");
        pixels.GetPixelColor(600, 740).Should().Be(SceneDrawing.Ground);
        pixels.GetPixelColor(10, 700).Should().Be(SceneDrawing.Ground);
        pixels.GetPixelColor(600, 650).Should().Be(page, "above the band the scene is the page's");
        pixels.GetPixelColor(600, 750).Should().Be(page, "below the band too");
        AnyPixel(pixels, SKRectI.Create(40, 678, 24, 24), static color => color.Red > 200 && color.Green < 150).Should().BeTrue("the alert mark is drawn in its red");
        AnyPixel(pixels, SKRectI.Create(78, 672, 240, 26), static color => color.Red > 220 && color.Green > 220 && color.Blue > 220).Should().BeTrue("the heading is drawn in white");
        AnyPixel(pixels, SKRectI.Create(78, 708, 240, 20), static color => color.Red is > 120 and < 200 && color.Blue > color.Red).Should().BeTrue("the cause is drawn in its grey");
        AnyPixel(pixels, SKRectI.Create(78, 708, 240, 20), static color => color.Red > 220 && color.Green > 220).Should().BeFalse("the cause line has no white of the heading's");
    }

    [Theory]
    [InlineData("rendered-only")]
    [InlineData("accepted-before")]
    [InlineData("accepted-after")]
    [InlineData("second-outage")]
    [InlineData("with-web-audio-down")]
    public void AfterAnOutputFailure_OnlyFramesTheDeviceAcceptsAfterTheNewestFailureBringDeniceAudioUp_AndEachOutageTakesItDown(string device)
    {
        // Both audio parts are Up as the start goes online on its lead's proof. Then the output records a failure while the run
        // keeps rendering the mixer. Rendered cycles, and frames the device accepted before the newest failure, never bring
        // Denice Audio Up; frames it accepts after the newest failure do, and an outage after a recovery takes it Down again.
        // Web Audio keeps its own state throughout.
        var outages = new OutputOutages(device);
        using FakeDesktopHost host = DeadlineRun(
            null,
            TimeSpan.FromSeconds(1),
            TimeSpan.FromSeconds(9),
            configure: static host => host.LeadPage.Answers = true,
            eachPump: outages.Pump);

        outages.ShouldHaveReported(host);
    }

    [Theory]
    [InlineData("later-failure", "recovers", true)]
    [InlineData("later-failure", "recovers-as-another-leaves", true)]
    [InlineData("later-failure", "no-stream", false)]
    [InlineData("later-failure", "joins-and-leaves", false)]
    [InlineData("later-failure", "fails-during", false)]
    [InlineData("later-failure", "refuses", false)]
    [InlineData("degraded-start", "recovers", true)]
    [InlineData("degraded-start", "no-stream", false)]
    public void WhileWebAudioIsDown_ItsOneRepairChecksThePageSilently_AndOnlyAClockThatAdvancedWithItsStreamInTheMixerBringsItUp(string down, string repairs, bool up)
    {
        // Web Audio goes Down either way: the start goes online without its lead's proof, or a browser audio failure is
        // recorded after a healthy start. The same repair follows: the page checks its audio silently under the repair's own
        // execution, which is released once the check ends, and the startup lead is never touched.
        bool failed = false;
        bool degraded = string.Equals(down, "degraded-start", StringComparison.Ordinal);
        using FakeDesktopHost host = DeadlineRun(
            degraded ? TimeSpan.FromSeconds(6) : null,
            TimeSpan.FromSeconds(1),
            TimeSpan.FromSeconds(12),
            configure: host =>
            {
                host.LeadPage.Answers = !degraded;
                host.LeadPage.Repairs = repairs;
            },
            eachPump: host =>
            {
                if (!degraded && !failed && OwnerLines(host).Any(static line => line.StartsWith("startup owner online ", StringComparison.Ordinal)))
                {
                    failed = true;
                    _ = ServiceLookup.Get<MixerCore>().RecordFailure(CallbackSites.Redirection, new RedirectionException("Chromium opened a stream in a format the redirection cannot take."));
                }
            });

        string[] webAudio = [.. AudioReportsOf(host).Where(static report => report.StartsWith(IStatus.WebEngineAudio + " ", StringComparison.Ordinal))];
        string[] before = degraded ? ["webengine.audio down"] : ["webengine.audio up", "webengine.audio down"];
        host.LeadPage.RepairExecutions.Should().NotIntersectWith(host.LeadPage.Executions, "each check runs under its own execution, never the startup lead's");
        if (up)
        {
            webAudio.Should().Equal([.. before, "webengine.audio up"], "one check brings it Up, and no failure recorded before it takes it Down again");
            host.LeadPage.RepairCalls.Should().Equal(["recover", "release"], "the first check brings it Up, whether or not another stream left meanwhile, and what it opened is released once it ends");
            string evidence = host.Status.Reports.Should().ContainSingle(static report => report.StartsWith("webengine.audio up the page checked", StringComparison.Ordinal)).Subject;
            evidence.Should().StartWith($"webengine.audio up {FakeLeadInPage.RecoveredEvidence}, with 1 browser stream(s) in the mixer that joined during the check, ", "the stream of the context the check opened is in the mixer as it ends, whether or not another left meanwhile").And.EndWith(" in all");
        }
        else
        {
            webAudio.Should().Equal(before, "Web Audio stays Down while a check fails");
            int calls = host.LeadPage.RepairCalls.Count;
            calls.Should().BeGreaterThanOrEqualTo(4, "the repair is tried again after its wait");
            host.LeadPage.RepairCalls.Should().Equal(Enumerable.Range(0, calls).Select(static i => i % 2 == 0 ? "recover" : "release"), "each check is released once it ends");
        }

        AudioReportsOf(host).Should().Contain("denice.audio up").And.NotContain("denice.audio down", "Denice Audio keeps its own state");
        host.Window.Presented.Should().OnlyContain(static presented => presented.StartupFailure == null, "a start online, whole or with Web Audio degraded, shows no startup failure");
    }

    [Theory]
    [InlineData("healthy", 4_666, "online")]
    [InlineData("degraded-exact-deadline", 6_000, "online")]
    [InlineData("degraded-between-keyframes", 6_100, "online")]
    [InlineData("degraded-45s-offset", 45_234, "online")]
    [InlineData("refused-exact-deadline", 6_000, "timeout")]
    [InlineData("stalled-150ms", 6_000, "online")]
    [InlineData("stalled-150ms-reduced", 6_000, "online")]
    [InlineData("stalled-190ms", 6_000, "online")]
    [InlineData("stalled-190ms-reduced", 6_000, "online")]
    [InlineData("stalled-200ms", 6_000, "output-stalled")]
    [InlineData("stalled-300ms", 6_000, "output-stalled")]
    [InlineData("forward-gap-150ms", 6_000, "missed-mixer-cycle")]
    public void TheStartsPublicationDiagnosticsAndEndLine_NeverComeBeforeItsHandoff_MeasuredOnTheRunsClock(string run, long handoffMs, string outcome)
    {
        // A characterization on the one run clock. The handoff is the scheduled hit sample's moment, derived here from the frame
        // clock: its origin lies 1 s after the run's zero (1.1 s between keyframes, 1.234 s in the 45 s case), and shared
        // keyframes come every 1/3 s on it. Healthy, the page is prepared at once and the finish's earliest jitter is the coin
        // formed at 1.333 s plus the lead's 2.28 s, 3.613 s, so the next shared keyframe, 3.667 s: 4,666 ms on the run's clock
        // (its whole milliseconds). Each deadline case's first shared keyframe at or after its deadline is 5 s on the frame
        // clock, and 44 s for 45 s from 1.234 s. Every other time is the simulated run clock observed when it happened, not a
        // device measurement. The stalls stop the output from 5,900 ms: "stalled" resumes it with its sample clock paused,
        // replaying the cycle that holds the hit late on its own frames; "forward-gap" resumes it with its sample clock run on,
        // so the hit's cycle is never rendered. A "-reduced" run has the OS's Reduce Motion on.
        Timing timing = TimedRun(run);
        _output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"timing run={run} handoff-ms={timing.HandoffMs} decision-ms={timing.DecisionMs} transition-ms={timing.TransitionMs} online-written-ms={timing.OnlineMs} diagnostics-callback-ms={timing.CallbackMs} thump-reported-ms={timing.ThumpMs} jitter-presented-ms={timing.JitterPresentedMs} jitter-slot-ms={timing.JitterSlotMs} first-present-from-transition-ms={timing.FirstPresentFromTransitionMs} mark-due-ms={timing.MarkDueMs} frames-from-mark={timing.FramesFromMark} looks-from-mark={timing.LooksFromMark} turn-shown={timing.TurnShown} after-online={timing.AfterOnline} end-written-ms={timing.EndMs} end={timing.End}"));

        using (new AssertionScope())
        {
            timing.HandoffMs.Should().Be(handoffMs, "the start's handoff is the one derived from the frame clock");
            timing.DecisionMs.Should().BeInRange(0, handoffMs + timing.ResumedAfterMs, "the mixer decides the hit's cycle when it renders it, ahead of its handoff unless the output stalled");
            if (string.Equals(outcome, "online", StringComparison.Ordinal))
            {
                timing.End.Should().Be("none");
                timing.TransitionMs.Should().Be(Math.Max(handoffMs, timing.DecisionMs), "the transition is the later of the scheduled sample and the decision, on the one run clock");
                timing.OnlineMs.Should().BeGreaterThanOrEqualTo(timing.TransitionMs, "the start is announced Online on the startup clock no earlier than its transition");
                timing.CallbackMs.Should().BeGreaterThanOrEqualTo(timing.TransitionMs, "the diagnostics start at the THUMP, never before it");
                timing.ThumpMs.Should().Be(timing.TransitionMs, "the THUMP's reported time is the transition");
                timing.DiagnosticsStarts.Should().Be(1);
                timing.JitterPresentedMs.Should().BeGreaterThan(-1, "the window shows the THUMP's jitter");
                timing.JitterPresentedMs.Should().Be(timing.FirstPresentFromTransitionMs, "the logo reacts on the first frame presented at or after the THUMP, with no loop or replay between");
                timing.LooksFromMark.Should().BeLessThanOrEqualTo(1, "from the mark the jitter is due at to the jitter, every frame holds the one finished pose");
                if (timing.JitterPresentedMs > timing.MarkDueMs + 17)
                {
                    timing.FramesFromMark.Should().BePositive("the window kept presenting frames while the logo waited for the THUMP");
                    timing.LooksFromMark.Should().Be(1);
                }

                timing.TurnShown.Should().Be("true", "the decision saw the coin's turn shown finished");
                timing.AfterOnline.Should().Be(0, "nothing of the start is planned, ended or examined after it went online");
                string webAudio = timing.LeadAnswered ? "webengine.audio up" : "webengine.audio down";
                timing.AudioAtCallback.Should().Be($"{webAudio}, denice.audio up", "each audio part's state is written before the start's observers and the diagnostics are told");
                timing.AudioReports.Should().Equal([webAudio, "denice.audio up"], "each audio part is reported once as the start went online, Web Audio Up only on its lead's proof and otherwise Down");
            }
            else
            {
                timing.End.Should().Be(outcome);
                timing.TransitionMs.Should().Be(-1);
                timing.EndMs.Should().BeGreaterThanOrEqualTo(string.Equals(outcome, "output-stalled", StringComparison.Ordinal) ? handoffMs + 200 : handoffMs, "an end is not announced before the handoff, a stall not before 200 ms after it");
                timing.OnlineMs.Should().Be(-1);
                timing.CallbackMs.Should().Be(-1);
                timing.DiagnosticsStarts.Should().Be(0);
                timing.JitterPresentedMs.Should().Be(-1, "a start that did not go online shows no THUMP");
                timing.AudioReports.Should().BeEmpty("a start that did not go online reports neither audio part");
            }
        }
    }

    [Fact]
    public void AMandatoryStepStillUnprovenAtTheDeadline_EndsTheStartNamingThatStep_NotTheWebAudioThatAlsoFailed()
    {
        // Deadline 6 s injected for the test. The page never loads and its status part is never reported, so its step, a
        // mandatory one, is never proven; the page's Web Audio is never prepared either. The deadline's finish is planned all the
        // same, its boundary names the page's step, and no THUMP follows.
        int diagnosticsStarts = 0;
        using FakeDesktopHost host = DeadlineRun(TimeSpan.FromSeconds(6), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(9), configure: static host => host.Script.Ready = false, diagnostics: () => diagnosticsStarts++, withheldPart: IStatus.WebEnginePage);

        string[] owner = OwnerLines(host);
        owner.Should().ContainSingle(line => line.StartsWith("startup owner finish state=planned kind=deadline ", StringComparison.Ordinal), "the deadline's finish is planned whatever is proven by then");
        owner.Should().NotContain(line => line.StartsWith("startup owner lead state=preparing ", StringComparison.Ordinal), "the lead is prepared only once every other step is proven");
        string end = owner.Should().ContainSingle(line => line.Contains(" cause=", StringComparison.Ordinal)).Subject;
        end.Should().StartWith($"startup owner attempt=1 state=refused cause=timeout step=\"{IStatus.WebEnginePage}\" ", "the end names the mandatory step the start still lacked, not the browser audio step");
        OwnerMilliseconds(end).Should().BeGreaterThanOrEqualTo(6_000, "the deadline's boundary decides at its handoff");
        string[] waits = [.. owner.Take(Array.IndexOf(owner, end)).Where(line => line.StartsWith("startup owner waiting=", StringComparison.Ordinal))];
        waits.Should().NotBeEmpty();
        waits[^1].Should().StartWith($"startup owner waiting=\"{IStatus.WebEnginePage}\" ", "the page's step was never proven: the start names it as the check it lacks");
        EndedOfflineNaming(host, $"startup owner attempt=1 state=refused cause=timeout step=\"{IStatus.WebEnginePage}\" ", diagnosticsStarts, "The application page didn’t respond.", "Denice — Application page didn’t respond");
    }

    [Fact]
    public void AnOutputThatNeverSuppliesACycle_EndsNamingTheStalledOutput200MsAfterTheDeadlinesScheduledHandoff_WithNoRelease()
    {
        // Deadline 6 s injected for the test, frame clock from 1 s. Denice Audio's output never renders a single cycle, so the
        // page's Web Audio is never prepared either. The deadline's finish is still planned with its handoff at 6 s; the cycle
        // that holds it never comes, and 200 ms after it the owner names the stalled output, with no release and no THUMP.
        int diagnosticsStarts = 0;
        using FakeDesktopHost host = DeadlineRun(TimeSpan.FromSeconds(6), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(9), configure: static host => host.MixerRuns = false, diagnostics: () => diagnosticsStarts++);

        string[] owner = OwnerLines(host);
        string planned = owner.Should().ContainSingle(line => line.StartsWith("startup owner finish state=planned kind=deadline ", StringComparison.Ordinal)).Subject;
        OwnerNumber(planned, "handoff-ms").Should().Be(6_000);
        string end = owner.Should().ContainSingle(line => line.Contains(" cause=", StringComparison.Ordinal)).Subject;
        end.Should().StartWith("startup owner attempt=1 state=lost cause=output-stalled step=\"mixer output\" ", "Denice Audio never supplied the final output cycle");
        OwnerMilliseconds(end).Should().BeInRange(6_200, 6_300, "the stall is named 200 ms after the scheduled handoff");
        EndedOfflineNaming(host, "startup owner attempt=1 state=lost cause=output-stalled step=\"mixer output\" ", diagnosticsStarts, "Denice Audio didn’t respond.", "Denice — Audio output didn’t respond");
    }

    private static double DistanceSquared(double[] points, int first, int second)
    {
        double dx = points[first * 3] - points[second * 3];
        double dy = points[(first * 3) + 1] - points[(second * 3) + 1];
        double dz = points[(first * 3) + 2] - points[(second * 3) + 2];
        return (dx * dx) + (dy * dy) + (dz * dz);
    }

    private static IPlatformBrowserFrameSink Frames(FakeDesktopHost host) => host.FrameSink;

    // The two audio parts' states now, as "webengine.audio down, denice.audio up", "none" for a part that has not reported.
    private static string AudioParts() =>
        string.Join(", ", new[] { IStatus.WebEngineAudio, IStatus.DeniceAudio }.Select(static part => ServiceLookup.Get<IStatus>().Read(part) is { State: MachineFactState.Known } fact ? $"{part} {IStatus.Word(fact.Value)}" : $"{part} none"));

    // Whether any pixel of a rectangle matches.
    private static bool AnyPixel(SKPixmap pixels, SKRectI area, Func<SKColor, bool> matches)
    {
        for (int y = area.Top; y < area.Bottom; y++)
        {
            for (int x = area.Left; x < area.Right; x++)
            {
                if (matches(pixels.GetPixelColor(x, y)))
                {
                    return true;
                }
            }
        }

        return false;
    }

    // Each report of an audio part in the order made, as its name and state.
    private static string[] AudioReportsOf(FakeDesktopHost host) =>
        [.. host.Status.Reports.Where(static report => report.StartsWith(IStatus.WebEngineAudio + " ", StringComparison.Ordinal) || report.StartsWith(IStatus.DeniceAudio + " ", StringComparison.Ordinal)).Select(static report => string.Join(' ', report.Split(' ').Take(2)))];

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

    // The hit's planned frame as StartupOwner.Plan places it: the commanded lead's heard-from frame plus the sound's cue frame.
    private static long PlannedHitFrame(FakeDesktopHost host)
    {
        string command = OwnerLines(host).Should().ContainSingle(line => line.Contains("lead state=commanded", StringComparison.Ordinal)).Subject;
        return (long)OwnerNumber(command, "heard-from") + HostSound.Inviting.CueFrame;
    }

    // Each attempt's three page calls name its own execution, and the two attempts' executions differ: the page refuses a
    // released execution for good.
    private static void EachAttemptsOwnPageExecution(FakeDesktopHost host)
    {
        List<Guid> executions = host.LeadPage.Executions;
        executions.Should().HaveCount(6);
        executions.Take(3).Should().AllBeEquivalentTo(executions[0], "the first attempt prepares, starts and releases one execution");
        executions.Skip(3).Should().AllBeEquivalentTo(executions[3], "the second attempt prepares, starts and releases one execution");
        executions[3].Should().NotBe(executions[0], "the second attempt's execution is a new one");
    }

    private static long RunMilliseconds() => ServiceLookup.Get<IRunClock>().Milliseconds;

    // A frame of the mixer's sequence as a moment on the run's clock, as StartupOwner logs a handoff's moment.
    private static long RunMillisecondsAtFrame(long frame) =>
        ServiceLookup.Get<IRunClock>().MillisecondsAt(FrameClock.Timestamp(MixerClock.Nanoseconds(frame)));

    // Both channels of a span hold only silence.
    private static void Silent(FakeDesktopHost.MixedSpan span, string because)
    {
        span.Left.AsSpan().IndexOfAnyExcept(0f).Should().Be(-1, because);
        span.Right.AsSpan().IndexOfAnyExcept(0f).Should().Be(-1, because);
    }

    // The positive control for a withheld hit's check: the span holds the whole hit, in both channels, from its first frame.
    private static void WholeHit(FakeDesktopHost.MixedSpan hit)
    {
        HostSound sound = HostSound.Inviting.FromCue();
        hit.Left.AsSpan().IndexOfAnyExcept(0f).Should().BeGreaterThanOrEqualTo(0, "the check hears the committed hit in the left channel");
        hit.Right.AsSpan().IndexOfAnyExcept(0f).Should().BeGreaterThanOrEqualTo(0, "the check hears the committed hit in the right channel");
        hit.Left.AsSpan().SequenceEqual(sound.Left).Should().BeTrue("the left channel holds every frame of the hit from its planned sample");
        hit.Right.AsSpan().SequenceEqual(sound.Right).Should().BeTrue("the right channel holds every frame of the hit from its planned sample");
    }

    // The late turn the run's test and the real checker's test both read: the last frame drawn 385 ms before the hit's
    // scheduled frame and the next 689 ms later, with the lead Proven throughout, the window closed after 9 s.
    private LateTurn RunALateTurn(FakeDesktopHost host, bool reducedMotion)
    {
        var turn = new LateTurn();
        _timeline = new StartupTimeline(_zero, _startupLines.Add, () => { }, () =>
        {
            turn.DiagnosticsStarts++;
            turn.CallbackMs = RunMilliseconds();
        });
        host.Motion.On = reducedMotion;
        host.Script.Ready = true;
        FakeDesktopHost.ReportPartsUp();
        long? scheduledMs = null;
        host.Window.OnPump = _ =>
        {
            Frames(host).OnAcceleratedFrame(new FakeFrame(PageTexture), CefColorType.Bgra8888, 1024, 768, 0, 0, 0, 0, popup: false);
            if (scheduledMs is null && OwnerLines(host).Any(line => line.Contains("lead state=commanded", StringComparison.Ordinal)))
            {
                scheduledMs = RunMillisecondsAtFrame(PlannedHitFrame(host));
            }

            long now = RunMilliseconds();
            host.FrameRunner.Held = scheduledMs is { } hit && now >= hit - LateTurnLastFrameBeforeHitMs && now < hit - LateTurnLastFrameBeforeHitMs + LateTurnGapMs;
        };
        CloseWindowAfter(host, TimeSpan.FromSeconds(9));

        _ = Run(host, recordingPath: null);
        return turn;
    }

    // The hit's span as StartupOwner.Plan places it: from the commanded lead's heard-from frame plus the sound's cue frame,
    // through the sound's end, with both channels as the mixer rendered them.
    private FakeDesktopHost.MixedSpan PlannedHit(FakeDesktopHost host) => HitSpan(host, PlannedHitFrame(host));

    // The hit's span from a frame of the mixer's sequence through the sound's end, with both channels as the mixer rendered them.
    private FakeDesktopHost.MixedSpan HitSpan(FakeDesktopHost host, long hitFrame)
    {
        int frames = HostSound.Inviting.Frames - HostSound.Inviting.CueFrame;
        FakeDesktopHost.MixedSpan span = host.MixedOver(hitFrame, frames);
        span.Left.Should().HaveCount(frames, "the rendered span covers the hit through its end");
        span.Right.Should().HaveCount(frames, "the rendered span covers the hit through its end");
        _output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"planned hit: hit-frame={hitFrame} from {span.Offset} frames ({span.Offset / (double)MixerCore.SampleRate:F4} s) after the first mixed frame, for {frames} frames, to {(span.Offset + frames) / (double)MixerCore.SampleRate:F4} s"));
        return span;
    }

    private FakeDesktopHost ProvenRun(FakeLeadInPage.Playing plays, int lateFrames, bool mixerRuns, bool reducedMotion = false, Action? diagnostics = null, bool strict = false)
    {
        var host = strict ? FakeDesktopHost.BeginStrict(_clock) : FakeDesktopHost.Begin(_clock);
        host.Motion.On = reducedMotion;
        host.Script.Ready = true;
        host.LeadPage.Plays = plays;
        host.LeadPage.LateFrames = lateFrames;
        host.MixerRuns = mixerRuns;
        FakeDesktopHost.ReportPartsUp();
        host.Window.OnPump = _ => Frames(host).OnAcceleratedFrame(new FakeFrame(PageTexture), CefColorType.Bgra8888, 1024, 768, 0, 0, 0, 0, popup: false);
        if (diagnostics is not null)
        {
            _timeline = new StartupTimeline(_zero, _startupLines.Add, () => { }, diagnostics);
        }

        CloseWindowAfter(host, TimeSpan.FromSeconds(8));
        _ = Run(host, recordingPath: null);
        return host;
    }

    // A run whose output skips once in each of the first attempts' leads, or once after the THUMP. The parts stay Up
    // throughout: each attempt's status steps are proven only by their sources' observations made after that attempt asked.
    private FakeDesktopHost SkippedRun(int skippedAttempts, int skipAt, bool reducedMotion, Action diagnostics, bool afterThump = false, bool strict = false)
    {
        var host = strict ? FakeDesktopHost.BeginStrict(_clock, new SequencedIds()) : FakeDesktopHost.Begin(_clock, new SequencedIds());
        host.Motion.On = reducedMotion;
        host.Script.Ready = true;
        host.SkippedFrames = 2_608;
        host.SkipAtLeadFrame = skipAt;
        host.SkippedAttempts = skippedAttempts;
        host.SkipAfterThump = afterThump;
        FakeDesktopHost.ReportPartsUp();
        host.Window.OnPump = _ => Frames(host).OnAcceleratedFrame(new FakeFrame(PageTexture), CefColorType.Bgra8888, 1024, 768, 0, 0, 0, 0, popup: false);
        _timeline = new StartupTimeline(_zero, _startupLines.Add, () => { }, diagnostics);
        CloseWindowAfter(host, TimeSpan.FromSeconds(20));
        _ = Run(host, recordingPath: null);
        return host;
    }

    // Runs one of the timing characterization's starts and reads, on the run's clock, the planned handoff and the pass in
    // which the fake output rendered the cycle holding the hit, which is when the mixer decided it. The fake renders one
    // 480-frame cycle ahead, and on resuming replays every cycle it missed on its original frames, or skips them. It reads
    // the online line, the diagnostics callback itself, the THUMP's reported time, an end line, and the window's first
    // presented frame showing the jitter, both when it was presented and the frame clock's slot it showed. A time that did
    // not happen reads -1.
    private Timing TimedRun(string run)
    {
        var probe = new TimingProbe();
        int resumedAfterMs = run switch
        {
            "stalled-150ms" or "stalled-150ms-reduced" or "forward-gap-150ms" => 150,
            "stalled-190ms" or "stalled-190ms-reduced" => 190,
            "stalled-200ms" => 200,
            "stalled-300ms" => 300,
            _ => 0,
        };
        long originMs = run switch
        {
            "degraded-between-keyframes" => 1_100,
            "degraded-45s-offset" => 1_234,
            _ => 1_000,
        };
        using FakeDesktopHost host = DeadlineRun(
            run is "healthy" or "degraded-45s-offset" ? null : TimeSpan.FromSeconds(6),
            TimeSpan.FromMilliseconds(originMs),
            TimeSpan.FromSeconds(run is "degraded-45s-offset" ? 47 : 9),
            configure: host =>
            {
                host.LeadPage.Answers = string.Equals(run, "healthy", StringComparison.Ordinal);
                host.SkipsGaps = run.StartsWith("forward-gap", StringComparison.Ordinal);
                host.Motion.On = run.EndsWith("-reduced", StringComparison.Ordinal);
                Action? pump = host.Script.OnPump;
                host.Script.OnPump = () =>
                {
                    pump?.Invoke();
                    probe.Rendered.Add(new RenderedPass(RunMilliseconds(), host.RenderedThrough));
                };
                Action? present = host.Window.DuringPresent;
                host.Window.DuringPresent = () =>
                {
                    present?.Invoke();
                    probe.Presents.Add(RunMilliseconds());
                };
            },
            eachPump: host =>
            {
                if (resumedAfterMs > 0)
                {
                    long now = RunMilliseconds();
                    host.MixerRuns = now < 5_900 || now >= 6_000 + resumedAfterMs;
                }
            },
            diagnostics: () =>
            {
                probe.DiagnosticsStarts++;
                probe.CallbackMs = RunMilliseconds();
                probe.AudioAtCallback = AudioParts();
            },
            withheldPart: string.Equals(run, "refused-exact-deadline", StringComparison.Ordinal) ? IStatus.WebEnginePage : null);

        return Observed(host, probe, originMs, resumedAfterMs);
    }

    // What a timed run left in its lines and the window's recording, on the run's clock.
    private Timing Observed(FakeDesktopHost host, TimingProbe probe, long originMs, int resumedAfterMs)
    {
        string[] owner = OwnerLines(host);
        string? online = owner.SingleOrDefault(line => line.StartsWith("startup owner online ", StringComparison.Ordinal));
        string? plan = owner.SingleOrDefault(line => line.StartsWith("startup owner finish state=planned kind=deadline ", StringComparison.Ordinal));
        string finish = owner.Single(line => line.StartsWith("startup owner finish state=planned ", StringComparison.Ordinal));
        string? end = owner.SingleOrDefault(line => line.Contains(" cause=", StringComparison.Ordinal));
        string? thump = _startupLines.SingleOrDefault(line => line.StartsWith("startup event=thump ", StringComparison.Ordinal));
        long hitFrame = online is not null ? (long)OwnerNumber(online, "boundary-frame") : (long)OwnerNumber(plan!, "handoff-frame");

        // Each presented frame's presentation time pairs with the recording's frame of the same place: the window records
        // after the hook, on the one draw thread.
        int jitter = host.Window.Presented.FindIndex(static presented => presented.Look.Jitter != 0);

        // The frames presented from the mark the jitter is due at up to the jitter: how many different looks they hold.
        double jitterAt = OwnerNumber(finish, "jitter-at");
        int mark = host.Window.Presented.FindIndex(presented => presented.Seconds >= jitterAt - 1e-9);
        int until = jitter < 0 ? host.Window.Presented.Count : jitter;
        FakeDesktopWindow.Presentation[] held = mark < 0 ? [] : [.. host.Window.Presented.Skip(mark).Take(until - mark)];
        int afterOnline = online is null ? 0 : owner.SkipWhile(line => !ReferenceEquals(line, online)).Skip(1)
            .Count(static line => line.StartsWith("startup owner finish ", StringComparison.Ordinal) || line.StartsWith("startup owner lead ", StringComparison.Ordinal) || line.Contains(" cause=", StringComparison.Ordinal));
        long transitionMs = online is null ? -1 : (long)OwnerNumber(online, "transition-ms");

        // The handoff is the scheduled hit sample's moment, read as the run's clock reads it, whatever the transition became.
        return new Timing(
            HandoffMs: ServiceLookup.Get<IRunClock>().MillisecondsAt(FrameClock.Timestamp(MixerClock.Nanoseconds(hitFrame))),
            DecisionMs: probe.Rendered.Where(pass => pass.Through > hitFrame).Select(pass => pass.Ms).DefaultIfEmpty(-1).First(),
            TransitionMs: transitionMs,
            OnlineMs: online is null ? -1 : OwnerMilliseconds(online),
            CallbackMs: probe.CallbackMs,
            ThumpMs: thump is null ? -1 : long.Parse(thump["startup event=thump ms=".Length..], CultureInfo.InvariantCulture),
            EndMs: end is null ? -1 : OwnerMilliseconds(end),
            End: end is null ? "none" : end.Split(" cause=")[1].Split(' ')[0],
            DiagnosticsStarts: probe.DiagnosticsStarts,
            ResumedAfterMs: resumedAfterMs,
            JitterPresentedMs: jitter < 0 ? -1 : probe.Presents[jitter],
            JitterSlotMs: jitter < 0 ? -1 : originMs + (long)(host.Window.Presented[jitter].Seconds * 1_000),
            TurnShown: online is null ? "none" : online.Split(" animation-turn-shown=")[1].Split(' ')[0])
        {
            FirstPresentFromTransitionMs = transitionMs < 0 ? -1 : probe.Presents.Where(ms => ms >= transitionMs).DefaultIfEmpty(-1).First(),
            MarkDueMs = originMs + (long)(jitterAt * 1_000),
            LooksFromMark = held.Select(static presented => presented.Look).Distinct().Count(),
            AudioAtCallback = probe.AudioAtCallback,
            AudioReports = AudioReportsOf(host),
            LeadAnswered = host.LeadPage.Answers,
            FramesFromMark = held.Length,
            AfterOnline = afterOnline,
        };
    }

    // A run with the registration production makes, a deadline injected for the test (null for production's 45 seconds) and
    // a frame clock whose origin lies originDelay after the run's zero: the run's clock is advanced that long before the run
    // begins. Every part but the withheld one is Up from the start, and the page's frames are drawn on each pump before the
    // test's own step. The owner's lines are written to the test's output.
    private FakeDesktopHost DeadlineRun(TimeSpan? deadline, TimeSpan originDelay, TimeSpan open, Action<FakeDesktopHost>? configure = null, Action<FakeDesktopHost>? eachPump = null, Action? diagnostics = null, IRandomGenerator? ids = null, string? withheldPart = null)
    {
        // Identities in sequence, as the real generator's: a run whose Web Audio goes Down has its repair's execution beside the
        // startup lead's, and one fixed identity would make the two one.
        var host = FakeDesktopHost.Begin(_clock, ids ?? new SequencedIds());
        host.StartupLimit = deadline;
        host.Script.Ready = true;
        configure?.Invoke(host);
        FakeDesktopHost.ReportPartsUp(withheldPart);
        host.Window.OnPump = _ =>
        {
            Frames(host).OnAcceleratedFrame(new FakeFrame(PageTexture), CefColorType.Bgra8888, 1024, 768, 0, 0, 0, 0, popup: false);
            eachPump?.Invoke(host);
        };
        if (diagnostics is not null)
        {
            _timeline = new StartupTimeline(_zero, _startupLines.Add, () => { }, diagnostics);
        }

        _clock.Advance(originDelay);
        CloseWindowAfter(host, open);
        _ = Run(host, recordingPath: null);
        foreach (string line in OwnerLines(host))
        {
            _output.WriteLine(line);
        }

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
    // A start that ended offline: one end naming its step, no Online, ready, THUMP or diagnostics, no online frame; and, for a
    // mandatory failure, its specific cause in the lower left of the frames after the end and its title once (the temporary
    // display, #335), or neither for a step the start may go on without.
    private void EndedOfflineNaming(FakeDesktopHost host, string endStart, int diagnosticsStarts, string? shown, string? title)
    {
        string[] owner = OwnerLines(host);
        string end = owner.Should().ContainSingle(line => line.Contains(" cause=", StringComparison.Ordinal), "the attempt ends once").Subject;
        end.Should().StartWith(endStart, "the end names the step that was lost");
        owner.Should().NotContain(line => line.StartsWith("startup owner online ", StringComparison.Ordinal));
        _startupLines.Should().NotContain(line => line.StartsWith("startup event=ready", StringComparison.Ordinal) || line.StartsWith("startup event=thump", StringComparison.Ordinal));
        diagnosticsStarts.Should().Be(0, "the diagnostics run starts only from the thump");
        host.Window.Presented.Should().OnlyContain(presented => presented.Look.Jitter == 0, "no online frame is drawn");
        if (shown is null)
        {
            host.Window.Presented.Should().OnlyContain(presented => presented.StartupFailure == null, "a step the start may go on without shows no failure");
            host.Window.Titles.Should().NotContain(shownTitle => shownTitle.StartsWith("Denice — ", StringComparison.Ordinal));
            return;
        }

        host.Window.Presented[^1].StartupFailure.Should().Be(shown, "the frames after the end show the specific cause in the lower left");
        host.Window.Presented.Select(static presented => presented.StartupFailure).Distinct(StringComparer.Ordinal).Should().Equal([null, shown], "the cause appears once the start has ended, and stays");
        host.Window.Titles.Should().Equal([title], "the title shows the cause once, on the window's status path");
    }

    /// <summary>A timing characterization's times on the run's clock, each -1 when it did not happen.</summary>
    private readonly record struct Timing(long HandoffMs, long DecisionMs, long TransitionMs, long OnlineMs, long CallbackMs, long ThumpMs, long EndMs, string End, int DiagnosticsStarts, int ResumedAfterMs, long JitterPresentedMs, long JitterSlotMs, string TurnShown)
    {
        /// <summary>Gets the first frame presented at or after the transition, on the run's clock; -1 without one.</summary>
        internal long FirstPresentFromTransitionMs { get; init; }

        /// <summary>Gets the moment the plan's jitter was due at, on the run's clock.</summary>
        internal long MarkDueMs { get; init; }

        /// <summary>Gets how many different looks the frames presented from the due mark up to the jitter hold.</summary>
        internal int LooksFromMark { get; init; }

        /// <summary>Gets how many frames were presented from the due mark up to the jitter.</summary>
        internal int FramesFromMark { get; init; }

        /// <summary>Gets the two audio parts' states as the diagnostics started, Web Audio's then Denice Audio's.</summary>
        internal string AudioAtCallback { get; init; } = "none";

        /// <summary>Gets each report of an audio part, its name and state.</summary>
        internal string[] AudioReports { get; init; } = [];

        /// <summary>Gets a value indicating whether the run's page answered its lead, the only proof of Web Audio.</summary>
        internal bool LeadAnswered { get; init; }

        /// <summary>Gets the owner's finish, lead and end lines written after the online line.</summary>
        internal int AfterOnline { get; init; }
    }

    /// <summary>A pass of a timed run's loop: when it was, on the run's clock, and the mixer frame its output rendered through.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct RenderedPass(long Ms, long Through);

    /// <summary>What a timed run observed on the run's clock while it ran.</summary>
    // After a degraded Online, on later passes: Denice Audio's output fails, then the web engine's graphics go down and recover.
    private sealed class AfterDegradedOnline(bool active)
    {
        private int _passes;

        internal int DiagnosticsStarts { get; private set; }

        internal string AtDiagnostics { get; private set; } = "none";

        internal string AtGraphicsRecovered { get; private set; } = "none";

        internal void Diagnostics()
        {
            DiagnosticsStarts++;
            AtDiagnostics = AudioParts();
        }

        internal void Pump(FakeDesktopHost host)
        {
            if (!active || !OwnerLines(host).Any(static line => line.StartsWith("startup owner online ", StringComparison.Ordinal)))
            {
                return;
            }

            _passes++;
            if (_passes == 30)
            {
                _ = ServiceLookup.Get<MixerCore>().RecordFailure(CallbackSites.MixerRender, new AudioDeviceException("The output device was lost."));
            }
            else if (_passes == 60)
            {
                ServiceLookup.Get<IStatus>().Report(IStatus.WebEngineGraphics, PartState.Down, "the gpu process exited");
            }
            else if (_passes == 90)
            {
                ServiceLookup.Get<IStatus>().Report(IStatus.WebEngineGraphics, PartState.Up, "a new gpu process drew");
                AtGraphicsRecovered = AudioParts();
            }
        }

        internal void ShouldHaveReported(FakeDesktopHost host)
        {
            // Web Audio is Down before the start's observers and the diagnostics are told; Denice Audio goes Down when its output
            // fails after Online; the graphics' recovery clears only the graphics, and no audio part is reported Up again.
            AtDiagnostics.Should().Be("webengine.audio down, denice.audio up", "Web Audio's failure is written before the THUMP's observers and the diagnostics");
            host.Status.Reports.Should().ContainSingle(report => report.StartsWith(IStatus.WebEngineAudio + " ", StringComparison.Ordinal))
                .Which.Should().StartWith("webengine.audio down the start went online without it, unproven: ", "the reason is the event's evidence for the step, with its fixed description");
            host.Status.Reports.Where(static report => report.StartsWith(IStatus.DeniceAudio + " ", StringComparison.Ordinal)).Should().SatisfyRespectively(
                static up => up.Should().StartWith("denice.audio up ", "the committed proof of the mixer's output"),
                static down => down.Should().Be("denice.audio down the mixer's output recorded 1 failure(s), first: The output device was lost.", "the output's failure after Online, reported once"));
            AtGraphicsRecovered.Should().Be("webengine.audio down, denice.audio down", "a recovered graphics process clears only its own part");
            ServiceLookup.Get<IStatus>().AnyDown.Should().BeTrue("both audio parts stay Down with no evidence they recovered");
        }
    }

    // After a healthy Online, on later passes: the output fails, and the device takes the mixer's output again or does not,
    // as each case of the Denice Audio recovery theory scripts.
    private sealed class OutputOutages(string device)
    {
        private const string Lost = "The output device was lost.";
        private const string Down = "denice.audio down the mixer's output recorded 1 failure(s), first: " + Lost;
        private const string Up = "denice.audio up the output's device accepted 240 frame(s) after its latest failure, ";
        private readonly bool _acceptedBefore = string.Equals(device, "accepted-before", StringComparison.Ordinal);
        private readonly bool _secondOutage = string.Equals(device, "second-outage", StringComparison.Ordinal);
        private readonly bool _webAudioDown = string.Equals(device, "with-web-audio-down", StringComparison.Ordinal);
        private readonly bool _accepts = string.Equals(device, "accepted-after", StringComparison.Ordinal) || string.Equals(device, "second-outage", StringComparison.Ordinal) || string.Equals(device, "with-web-audio-down", StringComparison.Ordinal);
        private readonly Dictionary<int, string> _parts = [];
        private bool _online;
        private int _passes;
        private long _cyclesAtFailure = -1;

        internal void Pump(FakeDesktopHost host)
        {
            _online = _online || OwnerLines(host).Any(static line => line.StartsWith("startup owner online ", StringComparison.Ordinal));
            if (!_online)
            {
                return;
            }

            _passes++;
            MixerCore mixer = ServiceLookup.Get<MixerCore>();
            if (_acceptedBefore && _passes <= 10)
            {
                // The device takes the output on every pass until it fails, the last time in the failure's own pass.
                host.AcceptedFrames += 240;
            }

            if (_passes == 10)
            {
                _cyclesAtFailure = mixer.Cycles;
                _ = mixer.RecordFailure(CallbackSites.MixerRender, new AudioDeviceException(Lost));
                if (_webAudioDown)
                {
                    _ = mixer.RecordFailure(CallbackSites.Redirection, new RedirectionException("Chromium opened a stream in a format the redirection cannot take."));
                }
            }
            else if ((_passes == 20 && _accepts) || (_passes == 40 && _secondOutage))
            {
                host.AcceptedFrames += 240;
            }
            else if (_passes == 30 && _secondOutage)
            {
                _ = mixer.RecordFailure(CallbackSites.MixerRender, new AudioDeviceException(Lost));
            }
            else if (_passes == 35 && _secondOutage)
            {
                // Accepted, then another failure in the same pass: the newer failure is the one to recover from.
                host.AcceptedFrames += 240;
                _ = mixer.RecordFailure(CallbackSites.MixerRender, new AudioDeviceException(Lost));
            }

            _parts[_passes] = AudioParts();
        }

        internal void ShouldHaveReported(FakeDesktopHost host)
        {
            _passes.Should().BeGreaterThan(50, "the run went on after its outages");
            host.Window.Presented.Should().OnlyContain(static presented => presented.StartupFailure == null, "a healthy start shows no startup failure, nor does a later outage");
            ServiceLookup.Get<MixerCore>().Cycles.Should().BeGreaterThan(_cyclesAtFailure, "the run kept rendering the mixer after the output failed");
            string[] deniceAudio = [.. host.Status.Reports.Where(static report => report.StartsWith(IStatus.DeniceAudio + " ", StringComparison.Ordinal))];
            if (!_accepts)
            {
                AudioReportsOf(host).Should().Equal(["webengine.audio up", "denice.audio up", "denice.audio down"], "rendered cycles, and frames accepted before the failure, are no evidence the device took the output since");
                deniceAudio[1].Should().Be(Down);
                host.AcceptedFrames.Should().Be(_acceptedBefore ? 2_400 : 0, "the device took frames only up to the failure");
                _parts[_passes].Should().Be("webengine.audio up, denice.audio down");
                return;
            }

            _parts[19].Should().Be(_webAudioDown ? "webengine.audio down, denice.audio down" : "webengine.audio up, denice.audio down", "nothing was accepted since the failure");
            if (_secondOutage)
            {
                AudioReportsOf(host).Should().Equal(["webengine.audio up", "denice.audio up", "denice.audio down", "denice.audio up", "denice.audio down", "denice.audio up"], "each outage takes Denice Audio Down once, and frames accepted after its newest failure bring it Up");
                deniceAudio[1..].Should().Equal(
                    [Down, Up + "1 failure(s) recorded in all", "denice.audio down the mixer's output recorded 2 failure(s), first: " + Lost, Up + "3 failure(s) recorded in all"],
                    "the second outage is reported once, and its recovery counts only what the device accepted after the third failure");
                _parts[38].Should().Be("webengine.audio up, denice.audio down", "the frames accepted just before the third failure do not count");
                _parts[_passes].Should().Be("webengine.audio up, denice.audio up");
                return;
            }

            AudioReportsOf(host).Should().Equal(
                _webAudioDown ? ["webengine.audio up", "denice.audio up", "denice.audio down", "webengine.audio down", "denice.audio up"] : ["webengine.audio up", "denice.audio up", "denice.audio down", "denice.audio up"],
                "Denice Audio comes Up on the frames accepted after its failure, and Web Audio keeps its own state");
            deniceAudio[1..].Should().Equal([Down, Up + "1 failure(s) recorded in all"], "the outage is reported once, and so is its recovery");
            _parts[_passes].Should().Be((_webAudioDown ? "webengine.audio down" : "webengine.audio up") + ", denice.audio up");
        }
    }

    // A page that fills its whole destination with one color, as a page whose startup text fills its lower left would.
    private sealed class FilledPage(SKColor color) : ILayerPainter
    {
        public void DrawLayer(SKCanvas canvas, SceneLayer layer, PictureSource source, SKRect destination)
        {
            using var paint = new SKPaint { Color = color };
            canvas.DrawRect(destination, paint);
        }
    }

    private sealed class TimingProbe
    {
        internal List<RenderedPass> Rendered { get; } = [];

        internal List<long> Presents { get; } = [];

        internal long CallbackMs { get; set; } = -1;

        internal int DiagnosticsStarts { get; set; }

        internal string AudioAtCallback { get; set; } = "none";
    }

    /// <summary>A step of no type the start trusts, in another step's name.</summary>
    private sealed class Impostor(string name) : IStartupStep
    {
        public string Name => name;

        public string Proof => "impostor";

        public Type? Source => null;

        public Task StartAsync(IStartupEvidence evidence, CancellationToken stop) => Task.CompletedTask;
    }

    /// <summary>Identities in sequence, each new one different from every earlier, as the real generator's are.</summary>
    private sealed class SequencedIds : IRandomGenerator
    {
        private int _next;

        public Guid NewGuid() => new(Interlocked.Increment(ref _next), 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);

        public string GetRandomFileName() => string.Create(CultureInfo.InvariantCulture, $"random-{Interlocked.Increment(ref _next)}.tmp");
    }

    // What the late turn's run told its diagnostics: how many runs it started, and when the first started.
    private sealed class LateTurn
    {
        internal int DiagnosticsStarts { get; set; }

        internal long CallbackMs { get; set; } = -1;
    }
}
