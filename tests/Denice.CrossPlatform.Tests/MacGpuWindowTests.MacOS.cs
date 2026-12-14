// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.CrossPlatform.MacOS.Browser;
using Denice.CrossPlatform.MacOS.Desktop;
using Denice.CrossPlatform.MacOS.Native;
using Denice.CrossPlatform.MacOS.Native.Hardware.Desktop;
using Denice.Desktop.Browser;
using Denice.Desktop.Frames;
using Denice.TestHelpers;
using FluentAssertions;
using SkiaSharp;
using Xilium.CefGlue;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The macOS desktop window's own part, against a GPU window and a Cocoa event loop with no GPU and no application:
/// encoder-aligned sizing, the content size in points, importing IOSurface frames into the page and popup layers, drawing
/// the core's layout (the orb in its slot), mouse mapping, Cocoa event dispatch and autorelease pools, and recreating the presentation surface when the window resizes.
/// Not hardware tests: they run on every Mac leg.
/// </summary>
public sealed class MacGpuWindowTests : IDisposable
{
    private readonly FakeCocoaEventLoop _cocoa = new();
    private readonly OrbScene _scene = OrbScene.Create((width, height) => SKSurface.Create(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul)));

    public void Dispose() => _scene.Dispose();

    [Theory]
    [InlineData(1024, 1, 1024)]
    [InlineData(1023.2, 1, 1024)]
    [InlineData(1001, 1, 1002)]
    [InlineData(511.5, 2, 1024)]
    [InlineData(400.25, 2, 802)]
    [InlineData(0.4, 1, 2)]
    public void TheDrawableSizeIsTheBackingPixelSizeRoundedUpToAnEvenEncoderDimension(double points, double scale, int expected) =>
        MacGpuWindow.EncoderAlignedPixels(points, scale).Should().Be(expected);

    [Fact]
    public void TheDrawableIsTheEncoderAlignedBackingSize_AndNoSurfaceIsMadeBeforeAFrame()
    {
        using var gpu = new FakeMetalWindow { CurrentGeometry = new WindowGeometry(800.5, 600, 2) };
        using TestLayer layer = TestLookup.Begin(Unfaked.Fail);
        using MacGpuWindow window = gpu.OpenWindow(layer, _cocoa);

        window.PixelSize.Should().Be(new SKSizeI(1602, 1200), "the core records a window-sized run at this even size");
        window.PointSize.Should().Be(new SKSizeI(800, 600), "the page's viewport is the window's content in points");
        window.Renderer.Should().Be("Metal");
        gpu.CreatedSurfaces.Should().BeEmpty("the recording's size is the encoder's, given with each copy, not the window's at its opening");
    }

    [Fact]
    public void MacOSKeepsTheTimersOnTimeWhileTheWindowIsOpen_AndStopsOnDispose()
    {
        using var gpu = new FakeMetalWindow();
        using TestLayer layer = TestLookup.Begin(Unfaked.Fail);
        MacGpuWindow window = gpu.OpenWindow(layer, _cocoa);

        _cocoa.TimelyActivities.Should().Be(1, "the window holds one timely activity while it is open");
        window.Dispose();
        window.Dispose();
        _cocoa.TimelyActivities.Should().Be(0, "disposing the window ends the activity once");
    }

    [Fact]
    public void PresentDrawsThePageOverTheSceneAtTheEncoderAlignedSize()
    {
        using var gpu = new FakeMetalWindow();
        using TestLayer layer = TestLookup.Begin(Unfaked.Fail);
        using MacGpuWindow window = gpu.OpenWindow(layer, _cocoa);
        Import(window, BrowserLayer.Page, 0, CefColorType.Bgra8888, 512, 384);

        window.Present(1.5, Layout(window, page: SKRect.Create(512, 384)), toScreen: true);

        gpu.PresentedSizes.Should().Equal(Size(1024, 768));
        gpu.LastPresented!.GetPixel(10, 10).Should().Be(SKColors.Red, "the page layer covers the whole scene");
        gpu.SharedReads.Should().Equal(new FakeMetalWindow.SharedRead(FakeSurfaces.Page, SKColorType.Bgra8888, 512, 384));
    }

    [Fact]
    public void ThePageVisibleRectangleIsStretchedOverThePageAndRgbaIsAccepted()
    {
        using var gpu = new FakeMetalWindow();
        using TestLayer layer = TestLookup.Begin(Unfaked.Fail);
        using MacGpuWindow window = gpu.OpenWindow(layer, _cocoa);

        Import(window, BrowserLayer.Page, 0, CefColorType.Rgba8888, 1024, 768);
        window.Present(0, Layout(window, page: SKRect.Create(512, 384)), toScreen: true);

        gpu.SharedReads.Should().Equal(new FakeMetalWindow.SharedRead(FakeSurfaces.Page, SKColorType.Rgba8888, 1024, 768));
        gpu.LastPresented!.GetPixel(1000, 700).Should().Be(SKColors.Red, "the visible quarter is stretched over the whole page");
    }

    [Fact]
    public void AFrameThatIsNotABorrowedIOSurfaceOrHasAnUnknownFormatIsRefused()
    {
        using var gpu = new FakeMetalWindow();
        using TestLayer layer = TestLookup.Begin(Unfaked.Fail);
        using MacGpuWindow window = gpu.OpenWindow(layer, _cocoa);
        Action noSurface = () => window.ImportBrowserFrame(BrowserLayer.Page, 0, null!, CefColorType.Bgra8888, 10, 10);
        Action pixmap = () => window.ImportBrowserFrame(BrowserLayer.Page, 0, new FakeFrame(3), CefColorType.Bgra8888, 10, 10);
        Action unknown = () => window.ImportBrowserFrame(BrowserLayer.Page, 0, new MacBrowserFrame(new IOSurfaceReference(FakeSurfaces.Page)), (CefColorType)99, 100, 100);

        noSurface.Should().Throw<BrowserFrameException>().WithMessage("*borrowed IOSurface*");
        pixmap.Should().Throw<BrowserFrameException>().WithMessage("*borrowed IOSurface*");
        unknown.Should().Throw<BrowserFrameException>().WithMessage("*color format 99*");
        gpu.SharedReads.Should().BeEmpty();
    }

    [Fact]
    public void AShownPopupIsDrawnAtItsRectangleAndAHiddenOneIsNot()
    {
        using var gpu = new FakeMetalWindow();
        using TestLayer layer = TestLookup.Begin(Unfaked.Fail);
        using MacGpuWindow window = gpu.OpenWindow(layer, _cocoa);
        Import(window, BrowserLayer.Page, 0, CefColorType.Bgra8888, 1024, 768);
        Import(window, BrowserLayer.Popup, 0, CefColorType.Bgra8888, 50, 40);

        window.Present(0, Layout(window, page: SKRect.Create(1024, 768), popup: SKRect.Create(50, 40), popupDestination: SKRect.Create(100, 200, 50, 40)), toScreen: true);
        gpu.LastPresented!.GetPixel(125, 220).Should().Be(SKColors.Lime);
        gpu.LastPresented.GetPixel(160, 220).Should().Be(SKColors.Red, "the popup ends at its width");

        window.Present(1, Layout(window, page: SKRect.Create(1024, 768), popupDestination: SKRect.Create(100, 200, 50, 40)), toScreen: true);
        gpu.LastPresented!.GetPixel(125, 220).Should().Be(SKColors.Red);
    }

    [Fact]
    public void APictureIsKeptWhileItsFrameSizeHoldsAndRecreatedWhenItChanges()
    {
        using var gpu = new FakeMetalWindow();
        using TestLayer layer = TestLookup.Begin(Unfaked.Fail);
        using MacGpuWindow window = gpu.OpenWindow(layer, _cocoa);

        Import(window, BrowserLayer.Page, 0, CefColorType.Bgra8888, 1024, 768);
        Import(window, BrowserLayer.Page, 0, CefColorType.Bgra8888, 1024, 768);
        Import(window, BrowserLayer.Page, 0, CefColorType.Bgra8888, 2048, 1536);
        Import(window, BrowserLayer.Page, 1, CefColorType.Bgra8888, 2048, 1536);

        gpu.CreatedPictures.Should().Equal([Size(1024, 768), Size(2048, 1536), Size(2048, 1536)], "one picture per frame size, each picture its own");
        gpu.PicturesReleased.Should().Be(1, "the replaced picture is released");
        gpu.CreatedSurfaces.Should().BeEmpty("pictures are not draw-context surfaces");
    }

    [Fact]
    public void TheOrbsSpriteSurfaceIsMadeOnThisWindowsDrawContext()
    {
        // The sprite's size is the orb's, checked once for every system (DesktopRunTests); here only where it is made.
        using var gpu = new FakeMetalWindow();
        using TestLayer layer = TestLookup.Begin(Unfaked.Fail);
        using MacGpuWindow window = gpu.OpenWindow(layer, _cocoa);

        using (OrbScene scene = OrbScene.Create(window.CreateSurface))
        {
            gpu.SurfaceWindows.Should().Equal([gpu.Opened.Single()], "the orb's sprite surface is made on this window's Metal draw context");
        }
    }

    [Fact]
    public void EachImportGoesIntoThePictureTheCoreGaveAndTheLayoutPicksWhichIsDrawn()
    {
        using var gpu = new FakeMetalWindow();
        using TestLayer layer = TestLookup.Begin(Unfaked.Fail);
        using MacGpuWindow window = gpu.OpenWindow(layer, _cocoa);
        gpu.PageColor = SKColors.Red;
        Import(window, BrowserLayer.Page, 0, CefColorType.Bgra8888, 1024, 768);
        gpu.PageColor = SKColors.Blue;
        Import(window, BrowserLayer.Page, 2, CefColorType.Bgra8888, 1024, 768);

        window.Present(0, Layout(window, page: SKRect.Create(1024, 768)) with { PageSource = new PictureSource(2, SKRect.Create(1024, 768)) }, toScreen: true);
        gpu.LastPresented!.GetPixel(10, 10).Should().Be(SKColors.Blue);
        window.Present(0, Layout(window, page: SKRect.Create(1024, 768)), toScreen: true);
        gpu.LastPresented!.GetPixel(10, 10).Should().Be(SKColors.Red, "picture 0 still holds the first frame");
    }

    [Fact]
    public void AFrameOffTheScreenIsStillDrawnForTheRecordingAndEachFrameIsSignalledAfterItsWork()
    {
        using var gpu = new FakeMetalWindow();
        using TestLayer layer = TestLookup.Begin(Unfaked.Fail);
        _ = layer.Use(FakePixelBuffer.NewService());
        using MacGpuWindow window = gpu.OpenWindow(layer, _cocoa);
        gpu.HoldGpu = true;

        window.Present(0, Layout(window), toScreen: false);
        FakePixelBuffer buffer = FakePixelBuffer.Create(3);
        using var reference = buffer.Reference();
        window.CopyRecordingFrame(reference, window.PixelSize);
        window.SignalFrame(0);

        gpu.PresentedSizes.Should().BeEmpty("the screen was skipped");
        gpu.SharedWrites.Should().ContainSingle("the recording still got the frame");
        gpu.SignalsSent.Should().Equal(1UL);
        window.CompletedFrames.Should().Be(0, "the GPU has not finished frame 0");
        gpu.FinishGpu();
        window.CompletedFrames.Should().Be(1, "frame 0 finished");
    }

    [Fact]
    public void ClosingReleasesThePicturesTheImportSideAndTheSignal()
    {
        using var gpu = new FakeMetalWindow();
        using TestLayer layer = TestLookup.Begin(Unfaked.Fail);
        MacGpuWindow window = gpu.OpenWindow(layer, _cocoa);
        Import(window, BrowserLayer.Page, 0, CefColorType.Bgra8888, 64, 64);
        Import(window, BrowserLayer.Popup, 1, CefColorType.Bgra8888, 32, 32);

        window.Dispose();

        gpu.ImportsOpened.Should().Be(1);
        gpu.ImportsClosed.Should().Be(1);
        gpu.PicturesReleased.Should().Be(2);
        window.CompletedFrames.Should().Be(0, "a closed window has no signal");
    }

    [Fact]
    public void ThePresentationSurfaceIsKeptWhileTheSizeHoldsAndRecreatedWhenTheWindowResizes()
    {
        using var gpu = new FakeMetalWindow();
        using TestLayer layer = TestLookup.Begin(Unfaked.Fail);
        using MacGpuWindow window = gpu.OpenWindow(layer, _cocoa);

        window.Present(0, Layout(window), toScreen: true);
        window.Present(0.1, Layout(window), toScreen: true);
        gpu.CurrentGeometry = new WindowGeometry(800, 300.5, 2);
        window.Present(0.2, Layout(window), toScreen: true);
        window.Present(0.3, Layout(window), toScreen: true);

        gpu.PresentedSizes.Should().Equal(Size(1024, 768), Size(1024, 768), Size(1600, 602), Size(1600, 602));
        gpu.CreatedSurfaces.Should().Equal([Size(1024, 768), Size(1600, 602)], "one presentation surface per drawable size");
    }

    [Fact]
    public void TheSceneCoversTheWholeWindowWithNoBars()
    {
        using var gpu = new FakeMetalWindow { CurrentGeometry = new WindowGeometry(2048, 768, 1) };
        using TestLayer layer = TestLookup.Begin(Unfaked.Fail);
        using MacGpuWindow window = gpu.OpenWindow(layer, _cocoa);

        window.Present(0, Layout(window), toScreen: true);

        gpu.LastPresented!.GetPixel(100, 384).Should().Be(SceneDrawing.Ground, "the scene is the window's whole content");
        gpu.LastPresented.GetPixel(2040, 10).Should().Be(SceneDrawing.Ground);
    }

    [Fact]
    public void TheOrbIsDrawnInTheSlotThePageReportedAtTheBackingScale()
    {
        using var gpu = new FakeMetalWindow { CurrentGeometry = new WindowGeometry(1024, 768, 2) };
        using TestLayer layer = TestLookup.Begin(Unfaked.Fail);
        using MacGpuWindow window = gpu.OpenWindow(layer, _cocoa);

        window.Present(1.5, Layout(window) with { OrbSlot = SKRect.Create(100, 100, 276, 276) }, toScreen: true);

        gpu.LastPresented!.GetPixel(476, 476).Should().NotBe(SceneDrawing.Ground, "the slot's centre, 238 points in, is 476 pixels at scale 2");
        gpu.LastPresented.GetPixel(1024, 1024).Should().Be(SceneDrawing.Ground, "the orb stays inside its slot");
    }

    [Fact]
    public void BeforeAnyFrameIsDrawnNoFrameCanBeRecorded()
    {
        using var gpu = new FakeMetalWindow();
        using TestLayer layer = TestLookup.Begin(Unfaked.Fail);
        _ = layer.Use(FakePixelBuffer.NewService());
        using MacGpuWindow window = gpu.OpenWindow(layer, _cocoa);

        Action read = () => window.ReadFrame(0, 0, window.PixelSize);
        read.Should().Throw<IOException>().WithMessage("No completed window frame*");
        using var reference = FakePixelBuffer.Create(1).Reference();
        Action copy = () => window.CopyRecordingFrame(reference, window.PixelSize);
        copy.Should().Throw<IOException>().WithMessage("No completed window frame*");
    }

    [Fact]
    public void WithoutADrawableNothingIsPresentedButTheFrameIsStillDrawnForTheRecording()
    {
        using var gpu = new FakeMetalWindow { HasDrawable = false };
        using TestLayer layer = TestLookup.Begin(Unfaked.Fail);
        _ = layer.Use(FakePixelBuffer.NewService());
        using MacGpuWindow window = gpu.OpenWindow(layer, _cocoa);

        window.Present(0, Layout(window), toScreen: true);

        gpu.PresentedSizes.Should().BeEmpty();
        using var reference = FakePixelBuffer.Create(1).Reference();
        window.CopyRecordingFrame(reference, window.PixelSize);
        gpu.SharedWrites.Should().ContainSingle("the recording never misses a slot (frame-ownership design)");
    }

    [Fact]
    public void ReadFrameReturnsThePresentedSceneAtTheRecordingSize()
    {
        using var gpu = new FakeMetalWindow();
        using TestLayer layer = TestLookup.Begin(Unfaked.Fail);
        using MacGpuWindow window = gpu.OpenWindow(layer, _cocoa);
        window.Present(0, Layout(window), toScreen: true);
        SKSizeI recording = window.PixelSize;
        int stride = recording.Width * 4;
        byte[] pixels = new byte[stride * recording.Height];
        GCHandle pinned = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try
        {
            window.ReadFrame(pinned.AddrOfPinnedObject(), stride, recording);
        }
        finally
        {
            pinned.Free();
        }

        int corner = ((10 * recording.Width) + 10) * 4;
        pixels.AsSpan(corner, 4).ToArray().Should().Equal(SceneDrawing.Ground.Blue, SceneDrawing.Ground.Green, SceneDrawing.Ground.Red, (byte)255);
    }

    [Fact]
    public void TheRecordingFrameIsDrawnIntoTheEncoderBuffersSurfaceAtTheRecordingSize()
    {
        using var gpu = new FakeMetalWindow { CurrentGeometry = new WindowGeometry(1024, 768, 2) };
        using TestLayer layer = TestLookup.Begin(Unfaked.Fail);
        _ = layer.Use(FakePixelBuffer.NewService());
        using MacGpuWindow window = gpu.OpenWindow(layer, _cocoa);
        Import(window, BrowserLayer.Page, 0, CefColorType.Bgra8888, 1024, 768);
        window.Present(0, Layout(window, page: SKRect.Create(1024, 768)), toScreen: true);
        FakePixelBuffer buffer = FakePixelBuffer.Create(3);
        using var reference = buffer.Reference();

        window.CopyRecordingFrame(reference, window.PixelSize);

        gpu.SharedWrites.Should().Equal(new FakeMetalWindow.SharedWrite(buffer.Surface, 2048, 1536));
        gpu.LastSharedWrite!.GetPixel(1024, 768).Should().Be(SKColors.Red);
    }

    [Fact]
    public void AFixedCompositionIsDrawnAtItsSizeAndShownFittedIntoTheDrawableWithBars()
    {
        using var gpu = new FakeMetalWindow { CurrentGeometry = new WindowGeometry(1024, 768, 1) };
        using TestLayer layer = TestLookup.Begin(Unfaked.Fail);
        using MacGpuWindow window = PresentFixedPage(gpu, layer);

        gpu.PresentedSizes.Should().Equal([Size(1024, 768)], "the drawable stays the window's backing size");
        gpu.CreatedSurfaces.Should().Equal([Size(1920, 1080)], "the composition, at the fixed size");
        gpu.CreatedPictures.Should().Equal([Size(1920, 1080)], "the page's picture, at the fixed size");
        gpu.LastPresented!.GetPixel(512, 384).Should().Be(SKColors.Red, "the composition is shown in the window");
        gpu.LastPresented.GetPixel(512, 90).Should().Be(SceneDrawing.Ground, "1920x1080 fits 1024x768 as 1024x576, with bars of the ground above");
        gpu.LastPresented.GetPixel(512, 680).Should().Be(SceneDrawing.Ground, "and below");
        gpu.LastPresented.GetPixel(512, 100).Should().Be(SKColors.Red);
    }

    [Fact]
    public void AFixedCompositionIsRecordedOneToOneAtTheEncodersSize()
    {
        using var gpu = new FakeMetalWindow { CurrentGeometry = new WindowGeometry(1024, 768, 1) };
        using TestLayer layer = TestLookup.Begin(Unfaked.Fail);
        using MacGpuWindow window = PresentFixedPage(gpu, layer);
        FakePixelBuffer buffer = FakePixelBuffer.Create(3);
        using var reference = buffer.Reference();

        window.CopyRecordingFrame(reference, new SKSizeI(1920, 1080));

        gpu.SharedWrites.Should().Equal(new FakeMetalWindow.SharedWrite(buffer.Surface, 1920, 1080));
        gpu.LastSharedWrite!.GetPixel(2, 2).Should().Be(SKColors.Red, "the composition fills the recording, with no bars");
        gpu.LastSharedWrite.GetPixel(1917, 1077).Should().Be(SKColors.Red);
    }

    [Theory]
    [InlineData(5, 512, 384, "move 960,540")]
    [InlineData(5, 0, 672, "move 0,0")]
    [InlineData(1, 1023, 97, "click 1918,1078 button 0 down x1")]
    public void MouseEventsOverAFixedSceneMapThroughTheFittedRectangle(int type, double x, double y, string expected)
    {
        // A 1024x768-point window shows the 1920x1080 scene as 1024x576 from 96 points down; Cocoa's origin is the bottom left.
        using var gpu = new FakeMetalWindow { CurrentGeometry = new WindowGeometry(1024, 768, 2) };
        gpu.AddEvent(1, new FakeCocoaEvent(type, x, y, Clicks: 1));
        var browser = new DesktopBrowserScript();
        using TestLayer layer = TestLookup.Begin(Unfaked.Fail);
        using MacGpuWindow window = gpu.OpenWindow(layer, _cocoa);

        window.HandleEvent(new AppKitEvent(1), browser.Browser(), new SceneFit(new SKSizeI(1920, 1080)));

        browser.Input.Should().Equal(expected);
    }

    [Theory]
    [InlineData(400, 700)]
    [InlineData(400, 20)]
    public void MouseEventsInABarBesideAFixedSceneAreNotForwarded(double x, double y)
    {
        using var gpu = new FakeMetalWindow { CurrentGeometry = new WindowGeometry(1024, 768, 1) };
        gpu.AddEvent(1, new FakeCocoaEvent(1, x, y));
        var browser = new DesktopBrowserScript();
        using TestLayer layer = TestLookup.Begin(Unfaked.Fail);
        using MacGpuWindow window = gpu.OpenWindow(layer, _cocoa);

        window.HandleEvent(new AppKitEvent(1), browser.Browser(), new SceneFit(new SKSizeI(1920, 1080)));

        browser.Input.Should().BeEmpty();
    }

    [Theory]
    [InlineData(1, "click 200,200 button 0 down x2")]
    [InlineData(2, "click 200,200 button 0 up x2")]
    [InlineData(3, "click 200,200 button 2 down x2")]
    [InlineData(4, "click 200,200 button 2 up x2")]
    [InlineData(25, "click 200,200 button 1 down x2")]
    [InlineData(26, "click 200,200 button 1 up x2")]
    [InlineData(5, "move 200,200")]
    [InlineData(6, "move 200,200")]
    [InlineData(7, "move 200,200")]
    [InlineData(27, "move 200,200")]
    public void MouseEventsAreMappedFromWindowPointsToPageCoordinates(int type, string expected)
    {
        // The page's viewport is the 2048x1536-point window: a point is a page pixel; Cocoa's origin is the bottom left.
        using var gpu = new FakeMetalWindow { CurrentGeometry = new WindowGeometry(2048, 1536, 1) };
        gpu.AddEvent(1, new FakeCocoaEvent(type, 200, 1336, Clicks: 2));
        var browser = new DesktopBrowserScript();
        using TestLayer layer = TestLookup.Begin(Unfaked.Fail);
        using MacGpuWindow window = gpu.OpenWindow(layer, _cocoa);

        window.HandleEvent(new AppKitEvent(1), browser.Browser(), SceneFit.FollowsWindow);

        browser.Input.Should().Equal(expected);
    }

    [Fact]
    public void MouseMappingKeepsTheWindowsPointsAtAnyBackingScale()
    {
        // 2048x768 points at scale 2: the page covers the whole window, one CSS pixel to one point, with no bars.
        using var gpu = new FakeMetalWindow { CurrentGeometry = new WindowGeometry(2048, 768, 2) };
        gpu.AddEvent(1, new FakeCocoaEvent(5, 612, 668));
        var browser = new DesktopBrowserScript();
        using TestLayer layer = TestLookup.Begin(Unfaked.Fail);
        using MacGpuWindow window = gpu.OpenWindow(layer, _cocoa);

        window.HandleEvent(new AppKitEvent(1), browser.Browser(), SceneFit.FollowsWindow);

        browser.Input.Should().Equal("move 612,100");
    }

    [Fact]
    public void EventsOfOtherWindowsNonMouseEventsAndEventsWithoutAWindowAreaAreNotForwarded()
    {
        using var gpu = new FakeMetalWindow();
        gpu.AddEvent(1, new FakeCocoaEvent(1, 10, 10, Own: false));
        gpu.AddEvent(2, new FakeCocoaEvent(10, 10, 10));
        gpu.AddEvent(3, new FakeCocoaEvent(5, 10, 10));
        var browser = new DesktopBrowserScript();
        using TestLayer layer = TestLookup.Begin(Unfaked.Fail);
        using MacGpuWindow window = gpu.OpenWindow(layer, _cocoa);

        window.HandleEvent(new AppKitEvent(1), browser.Browser(), SceneFit.FollowsWindow);
        window.HandleEvent(new AppKitEvent(2), browser.Browser(), SceneFit.FollowsWindow);
        gpu.CurrentGeometry = new WindowGeometry(0, 0, 1);
        window.HandleEvent(new AppKitEvent(3), browser.Browser(), SceneFit.FollowsWindow);

        browser.Input.Should().BeEmpty();
    }

    [Fact]
    public void PumpedCocoaEventsGoToTheWindowThenToTheApplicationThenTheWindowsUpdate()
    {
        using var gpu = new FakeMetalWindow();
        gpu.AddEvent(7, new FakeCocoaEvent(1, 100, 668));
        gpu.AddEvent(8, new FakeCocoaEvent(5, 100, 668, Own: false));
        var browser = new DesktopBrowserScript();
        using TestLayer layer = TestLookup.Begin(Unfaked.Fail);
        using MacGpuWindow window = gpu.OpenWindow(layer, _cocoa);
        _cocoa.Queue(7, 8);
        layer.Use(browser.Browser());

        window.PumpEvents(SceneFit.FollowsWindow);

        browser.Input.Should().Equal("click 100,100 button 0 down x1");
        _cocoa.Sent.Should().Equal(7, 8);
        _cocoa.Pumps.Should().Be(1, "the application's windows update once per pump");
    }

    [Fact]
    public void EachIterationHasItsOwnAutoreleasePoolAndTheWindowsPoolEndsWithIt()
    {
        using var gpu = new FakeMetalWindow();
        using TestLayer layer = TestLookup.Begin(Unfaked.Fail);
        MacGpuWindow window = gpu.OpenWindow(layer, _cocoa);
        _cocoa.OpenPools.Should().Be(1, "the window lives in its own pool");

        using (window.BeginIteration())
        {
            _cocoa.OpenPools.Should().Be(2);
        }

        _cocoa.OpenPools.Should().Be(1);
        window.Dispose();
        _cocoa.OpenPools.Should().Be(0);
    }

    [Fact]
    public void ARecordingFailureIsShownInTheTitleAndTheWindowClosesWithItsGpuWork()
    {
        using var gpu = new FakeMetalWindow();
        using TestLayer layer = TestLookup.Begin(Unfaked.Fail);
        MacGpuWindow window = gpu.OpenWindow(layer, _cocoa);
        window.IsOpen.Should().BeTrue();
        gpu.Visible = false;
        window.IsOpen.Should().BeFalse();

        window.ShowStatus("DENICE — Recording failed: disk full");
        window.Dispose();
        window.Dispose();

        gpu.Titles.Should().Equal("DENICE — Recording failed: disk full");
        gpu.GpuWaits.Should().Be(1);
        gpu.Closes.Should().Be(1);
        window.ReleaseFailed.Should().BeFalse();
    }

    private static SKSizeI Size(int width, int height) => new(width, height);

    /// <summary>Imports the layer's fake IOSurface into one of its pictures.</summary>
    private static void Import(MacGpuWindow window, BrowserLayer layer, int picture, CefColorType format, int width, int height) =>
        window.ImportBrowserFrame(layer, picture, new MacBrowserFrame(new IOSurfaceReference(layer == BrowserLayer.Popup ? FakeSurfaces.Popup : FakeSurfaces.Page)), format, width, height);

    /// <summary>Opens a window and presents a red page over a fixed 1920x1080 composition.</summary>
    private MacGpuWindow PresentFixedPage(FakeMetalWindow gpu, TestLayer layer)
    {
        _ = layer.Use(FakePixelBuffer.NewService());
        MacGpuWindow window = gpu.OpenWindow(layer, _cocoa);
        var composition = new SKSizeI(1920, 1080);
        Import(window, BrowserLayer.Page, 0, CefColorType.Bgra8888, composition.Width, composition.Height);
        SKRect bounds = SKRect.Create(composition.Width, composition.Height);
        window.Present(0, new SceneLayout(_scene, composition, bounds, window.PixelSize, null, new PictureSource(0, bounds), null, default, OrbPose.AtRest(OrbLook.Idle)), toScreen: true);
        return window;
    }

    private SceneLayout Layout(MacGpuWindow window, SKRect? page = null, SKRect? popup = null, SKRect popupDestination = default)
    {
        SKSizeI size = window.PixelSize;
        PictureSource? pageSource = page is { } pageVisible ? new PictureSource(0, pageVisible) : null;
        PictureSource? popupSource = popup is { } popupVisible ? new PictureSource(0, popupVisible) : null;
        return new SceneLayout(_scene, window.PointSize, SKRect.Create(size.Width, size.Height), size, null, pageSource, popupSource, popupDestination, OrbPose.AtRest(OrbLook.Idle));
    }
}
