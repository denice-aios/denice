// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.CrossPlatform.MacOS.Desktop;
using Denice.CrossPlatform.MacOS.Hardware.Desktop;
using FluentAssertions;
using SkiaSharp;
using Xilium.CefGlue;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The macOS compositor's own logic, against a GPU window with no GPU: encoder-aligned sizing, aspect fit, the page and
/// popup layers, mouse mapping, and recreating the presentation surface when the window resizes. Not hardware tests: they
/// run on every Mac leg.
/// </summary>
public sealed class MacGpuWindowTests
{
    private static readonly SKColor SceneBackground = new(5, 8, 18);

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
    public void TheRecordingSizeIsTheInitialEncoderAlignedDrawable()
    {
        using var gpu = new FakeMetalWindow { CurrentGeometry = new WindowGeometry(800.5, 600, 2) };
        using MacGpuWindow window = MacGpuWindow.Create(gpu);

        window.RecordingWidth.Should().Be(1602);
        window.RecordingHeight.Should().Be(1200);
        gpu.CreatedSurfaces.Should().Equal(Size(1024, 768), Size(1024, 768), Size(1024, 768), Size(1602, 1200));
    }

    [Theory]
    [InlineData(1024, 768, 1920, 1080, 240, 0, 1440, 1080)]
    [InlineData(1024, 768, 1024, 1024, 0, 128, 1024, 768)]
    [InlineData(1024, 768, 2048, 1536, 0, 0, 2048, 1536)]
    public void AspectFitCentresTheImageWithoutChangingItsShape(int imageWidth, int imageHeight, int width, int height, float x, float y, float fitWidth, float fitHeight) =>
        MacGpuWindow.AspectFit(imageWidth, imageHeight, width, height).Should().Be(SKRect.Create(x, y, fitWidth, fitHeight));

    [Fact]
    public void RenderPresentsTheSceneAtTheEncoderAlignedSizeWithTheOrbAndPage()
    {
        using var gpu = new FakeMetalWindow();
        using MacGpuWindow window = MacGpuWindow.Create(gpu);
        window.CopyBrowserSurface(FakeSurfaces.Page, (int)CefColorType.Bgra8888, 512, 384, 0, 0, 0, 0, popup: false);

        window.Render(1.5);

        gpu.OrbTimes.Should().Equal(1.5);
        gpu.PresentedSizes.Should().Equal(Size(1024, 768));
        gpu.LastPresented!.GetPixel(10, 10).Should().Be(SKColors.Red, "the page layer covers the whole scene");
        gpu.SharedReads.Should().Equal(new FakeMetalWindow.SharedRead(FakeSurfaces.Page, SKColorType.Bgra8888, 512, 384));
    }

    [Fact]
    public void ThePageVisibleRectangleIsTheCopiedSourceAndRgbaIsAccepted()
    {
        using var gpu = new FakeMetalWindow();
        using MacGpuWindow window = MacGpuWindow.Create(gpu);

        window.CopyBrowserSurface(FakeSurfaces.Page, (int)CefColorType.Rgba8888, 1024, 768, 0, 0, 512, 384, popup: false);
        window.Render(0);

        gpu.SharedReads.Should().Equal(new FakeMetalWindow.SharedRead(FakeSurfaces.Page, SKColorType.Rgba8888, 1024, 768));
        gpu.LastPresented!.GetPixel(1000, 700).Should().Be(SKColors.Red, "the visible quarter is stretched over the whole page");
    }

    [Fact]
    public void AnEmptyOrZeroSizedSharedSurfaceIsIgnoredAndAnUnknownFormatFails()
    {
        using var gpu = new FakeMetalWindow();
        using MacGpuWindow window = MacGpuWindow.Create(gpu);

        window.CopyBrowserSurface(0, (int)CefColorType.Bgra8888, 100, 100, 0, 0, 0, 0, popup: false);
        window.CopyBrowserSurface(FakeSurfaces.Page, (int)CefColorType.Bgra8888, 0, 100, 0, 0, 0, 0, popup: false);
        window.CopyBrowserSurface(FakeSurfaces.Page, (int)CefColorType.Bgra8888, 100, -1, 0, 0, 0, 0, popup: false);
        gpu.SharedReads.Should().BeEmpty();

        Action unknown = () => window.CopyBrowserSurface(FakeSurfaces.Page, 99, 100, 100, 0, 0, 0, 0, popup: false);
        unknown.Should().Throw<InvalidOperationException>().WithMessage("*color format 99*");
    }

    [Fact]
    public void AVisiblePopupIsDrawnAtItsRectangleAndAHiddenOneIsNot()
    {
        using var gpu = new FakeMetalWindow();
        using MacGpuWindow window = MacGpuWindow.Create(gpu);
        window.CopyBrowserSurface(FakeSurfaces.Page, (int)CefColorType.Bgra8888, 1024, 768, 0, 0, 0, 0, popup: false);
        window.Popup(true, 100, 200, 50, 40);
        window.CopyBrowserSurface(FakeSurfaces.Popup, (int)CefColorType.Bgra8888, 50, 40, 0, 0, 0, 0, popup: true);

        window.Render(0);
        gpu.LastPresented!.GetPixel(125, 220).Should().Be(SKColors.Lime);
        gpu.LastPresented.GetPixel(160, 220).Should().Be(SKColors.Red, "the popup ends at its width");

        window.Popup(false, 100, 200, 50, 40);
        window.Render(1);
        gpu.LastPresented!.GetPixel(125, 220).Should().Be(SKColors.Red);
    }

    [Fact]
    public void ThePresentationSurfaceIsKeptWhileTheSizeHoldsAndRecreatedWhenTheWindowResizes()
    {
        using var gpu = new FakeMetalWindow();
        using MacGpuWindow window = MacGpuWindow.Create(gpu);

        window.Render(0);
        window.Render(0.1);
        gpu.CurrentGeometry = new WindowGeometry(800, 300.5, 2);
        window.Render(0.2);
        window.Render(0.3);

        gpu.PresentedSizes.Should().Equal(Size(1024, 768), Size(1024, 768), Size(1600, 602), Size(1600, 602));
        gpu.CreatedSurfaces.Skip(4).Should().Equal([Size(1024, 768), Size(1600, 602)], "one presentation surface per drawable size");
    }

    [Fact]
    public void TheSceneIsPillarboxedIntoAWiderDrawable()
    {
        using var gpu = new FakeMetalWindow { CurrentGeometry = new WindowGeometry(2048, 768, 1) };
        using MacGpuWindow window = MacGpuWindow.Create(gpu);

        window.Render(0);

        gpu.LastPresented!.GetPixel(100, 384).Should().Be(SKColors.Black, "the bars beside the scene are black");
        gpu.LastPresented.GetPixel(1024, 384).Should().Be(SceneBackground);
    }

    [Fact]
    public void WithoutADrawableNothingIsPresentedAndNoFrameCanBeRecorded()
    {
        using var gpu = new FakeMetalWindow { HasDrawable = false };
        using MacGpuWindow window = MacGpuWindow.Create(gpu);

        window.Render(0);

        gpu.PresentedSizes.Should().BeEmpty();
        gpu.CreatedSurfaces.Should().HaveCount(4, "the presentation surface is created only for a drawable");
        Action read = () => window.ReadFrame(0, 0);
        read.Should().Throw<IOException>().WithMessage("No completed window frame*");
        using var reference = FakePixelBuffer.Create(1).Reference();
        Action copy = () => window.CopyRecordingFrame(reference);
        copy.Should().Throw<IOException>().WithMessage("No completed window frame*");
    }

    [Fact]
    public void ReadFrameReturnsThePresentedSceneAtTheRecordingSize()
    {
        using var gpu = new FakeMetalWindow();
        using MacGpuWindow window = MacGpuWindow.Create(gpu);
        window.Render(0);
        int stride = window.RecordingWidth * 4;
        byte[] pixels = new byte[stride * window.RecordingHeight];
        GCHandle pinned = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try
        {
            window.ReadFrame(pinned.AddrOfPinnedObject(), stride);
        }
        finally
        {
            pinned.Free();
        }

        int center = ((window.RecordingHeight / 2 * window.RecordingWidth) + (window.RecordingWidth / 2)) * 4;
        pixels.AsSpan(center, 4).ToArray().Should().Equal(SceneBackground.Blue, SceneBackground.Green, SceneBackground.Red, (byte)255);
    }

    [Fact]
    public void TheRecordingFrameIsDrawnIntoTheEncoderBuffersSurfaceAtTheRecordingSize()
    {
        using var gpu = new FakeMetalWindow { CurrentGeometry = new WindowGeometry(1024, 768, 2) };
        using MacGpuWindow window = MacGpuWindow.Create(gpu);
        window.CopyBrowserSurface(FakeSurfaces.Page, (int)CefColorType.Bgra8888, 1024, 768, 0, 0, 0, 0, popup: false);
        window.Render(0);
        FakePixelBuffer buffer = FakePixelBuffer.Create(3);
        using var reference = buffer.Reference();

        window.CopyRecordingFrame(reference);

        gpu.SharedWrites.Should().Equal(new FakeMetalWindow.SharedWrite(buffer.Surface, 2048, 1536));
        gpu.LastSharedWrite!.GetPixel(1024, 768).Should().Be(SKColors.Red);
    }

    [Theory]
    [InlineData(1, "click 100,100 button 0 down x2")]
    [InlineData(2, "click 100,100 button 0 up x2")]
    [InlineData(3, "click 100,100 button 2 down x2")]
    [InlineData(4, "click 100,100 button 2 up x2")]
    [InlineData(25, "click 100,100 button 1 down x2")]
    [InlineData(26, "click 100,100 button 1 up x2")]
    [InlineData(5, "move 100,100")]
    [InlineData(6, "move 100,100")]
    [InlineData(7, "move 100,100")]
    [InlineData(27, "move 100,100")]
    public void MouseEventsAreMappedFromWindowPointsToPageCoordinates(int type, string expected)
    {
        // A 2048x1536-point window shows the 1024x768 page at scale 2 with no bars; Cocoa's origin is the bottom left.
        using var gpu = new FakeMetalWindow { CurrentGeometry = new WindowGeometry(2048, 1536, 1) };
        gpu.AddEvent(1, new FakeCocoaEvent(type, 200, 1336, Clicks: 2));
        var browser = new DesktopBrowserScript();
        using MacGpuWindow window = MacGpuWindow.Create(gpu);

        window.HandleEvent(1, browser.Browser());

        browser.Input.Should().Equal(expected);
    }

    [Fact]
    public void MouseMappingRemovesTheLetterboxOffset()
    {
        // 2048x768 points: scale 1, the page is centred with 512-point bars on both sides.
        using var gpu = new FakeMetalWindow { CurrentGeometry = new WindowGeometry(2048, 768, 1) };
        gpu.AddEvent(1, new FakeCocoaEvent(5, 612, 668));
        var browser = new DesktopBrowserScript();
        using MacGpuWindow window = MacGpuWindow.Create(gpu);

        window.HandleEvent(1, browser.Browser());

        browser.Input.Should().Equal("move 100,100");
    }

    [Fact]
    public void EventsOfOtherWindowsAndNonMouseEventsAreNotForwarded()
    {
        using var gpu = new FakeMetalWindow();
        gpu.AddEvent(1, new FakeCocoaEvent(1, 10, 10, Own: false));
        gpu.AddEvent(2, new FakeCocoaEvent(10, 10, 10));
        var browser = new DesktopBrowserScript();
        using MacGpuWindow window = MacGpuWindow.Create(gpu);

        window.HandleEvent(1, browser.Browser());
        window.HandleEvent(2, browser.Browser());

        browser.Input.Should().BeEmpty();
    }

    [Fact]
    public void ARecordingFailureIsShownInTheTitleAndTheWindowClosesWithItsGpuWork()
    {
        using var gpu = new FakeMetalWindow();
        MacGpuWindow window = MacGpuWindow.Create(gpu);
        window.IsOpen.Should().BeTrue();
        gpu.Visible = false;
        window.IsOpen.Should().BeFalse();

        window.ShowTitle("DENICE — Recording failed: disk full");
        window.Render(0);
        window.Dispose();
        window.Dispose();

        gpu.Titles.Should().Equal("DENICE — Recording failed: disk full");
        gpu.GpuWaits.Should().Be(1);
        gpu.Disposals.Should().Be(1);
    }

    private static SKSizeI Size(int width, int height) => new(width, height);
}
