// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Failures;
using Denice.CrossPlatform.Windows.Browser;
using Denice.CrossPlatform.Windows.Desktop;
using Denice.CrossPlatform.Windows.Native.Hardware.Desktop;
using Denice.Desktop.Browser;
using Denice.Desktop.Frames;
using Denice.TestHelpers;
using FluentAssertions;
using SkiaSharp;
using Xilium.CefGlue;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The Windows window's frame-ownership logic (Decision 2B) against a GPU, ANGLE and Skia with no hardware, under a real
/// Win32 window (no graphics adapter is needed): the import device on the draw device's adapter, the shared fence the draw
/// device signals and the import device reads, imports into the layers' pictures on the import device, each picture bound
/// once on the draw context, the screen skipped but the frame composed when not to screen, no GPU wait while drawing, and
/// the release of everything. Not hardware tests: they run on every Windows leg.
/// </summary>
public sealed class WindowsDesktopWindowTests : IDisposable
{
    private const nint BrowserTexture = 0x5500;
    private readonly FakeGraphicsAdapters _gpu = new(new DisplayAdapter("Fake GPU", 0x10DE, 0x2204, false, 0x1_0000_A001));
    private readonly FakeAngle _angle = new();
    private readonly FakeSkiaGpu _skia = new();
    private readonly OrbScene _scene = OrbScene.Create((width, height) => SKSurface.Create(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul)));
    private readonly WindowsDesktopWindow _window = new();

    /// <summary>Gets the compositor's draw device, created first.</summary>
    private FakeGpuDevice Draw => _gpu.Created[0];

    /// <summary>Gets the main thread's import device, created on the same adapter.</summary>
    private FakeGpuDevice Import => _gpu.Created[1];

    /// <summary>Gets the draw device's pointer to the picture it opened last.</summary>
    private nint LastDrawnPicture => Draw.Opened[^1].NativePointer;

    public void Dispose()
    {
        // A test's own fake layer has ended by now; the window releases its fence references through the same fakes.
        using (Fake())
        {
            _window.Dispose();
        }

        _scene.Dispose();
    }

    [Fact]
    public void OpeningCreatesTheImportDeviceOnTheDrawDevicesAdapterAndTheSharedFenceBetweenThem()
    {
        using TestLayer t = Fake();
        Open();

        _gpu.Created.Should().HaveCount(2);
        _gpu.CreateAttempts.Should().Equal(0u, 0u);
        FakeGpuSharedFence signalled = Draw.CreatedSharedFences.Single();
        Import.OpenedSharedFences.Should().ContainSingle();
        Import.CreatedSharedFences.Should().BeEmpty();
        _gpu.ClosedHandles.Should().ContainSingle("the fence's handle is closed once the import device opened it");
        signalled.Signals.Should().BeEmpty();
        _window.CompletedFrames.Should().Be(0);
        _angle.CurrentSurfaces[^1].Should().Be(0, "the draw context is released for the frames thread");
    }

    [Fact]
    public void AFrameIsCopiedIntoTheLayersPictureOnTheImportDeviceAndOpenedOnceOnTheDrawDevice()
    {
        using TestLayer t = Fake();
        Open();

        ImportPage(1);

        Import.OpenedHandles.Should().Equal(BrowserTexture);
        Import.Copies.Single().Destination.Should().BeSameAs(Import.Created.Single());
        Import.CreatedUses.Single().Should().HaveFlag(GpuTextureUse.Shared);
        Draw.Opened.Should().ContainSingle();
        Draw.Copies.Should().BeEmpty("the main thread never uses the draw device's context");
    }

    [Fact]
    public void AnUnsupportedColorFormatIsRefused()
    {
        using TestLayer t = Fake();
        Open();

        Action import = () => _window.ImportBrowserFrame(BrowserLayer.Page, 0, new WindowsBrowserFrame(new D3D11SharedTexture(BrowserTexture)), (CefColorType)99, 64, 48);

        import.Should().Throw<BrowserFrameException>().WithMessage("CEF supplied an unsupported Windows GPU color format.");
        Import.OpenedHandles.Should().BeEmpty();
    }

    [Fact]
    public void EachPictureIsBoundOnceAndAFrameNotToScreenIsComposedWithoutTheSwap()
    {
        using TestLayer t = Fake();
        Open();
        ImportPage(0);
        _window.BeginDrawing();
        nint picture = LastDrawnPicture;

        Present(toScreen: false);
        Present(toScreen: false);

        _angle.ImportedTextures.Should().Equal(picture);
        _angle.Presented.Should().BeEmpty();
        _skia.Textures.Should().HaveCount(2);
        Present(toScreen: true);
        _angle.Presented.Should().ContainSingle();
        _angle.ImportedTextures.Should().Equal(picture, Draw.Created[0].NativePointer);
        _skia.FlushesAndWaits.Should().Be(0, "nothing on the frames thread waits for the GPU");
        _angle.Finishes.Should().Be(0);
    }

    [Fact]
    public void APictureMadeAgainIsBoundAgainAndItsOldBindingReleased()
    {
        using TestLayer t = Fake();
        Open();
        ImportPage(0);
        _window.BeginDrawing();
        Present(toScreen: false);
        nint first = _angle.Images.Single();

        Import.SharedLayout = new GpuTextureLayout(80, 60, GpuFormat.Bgra8, 1, 1, 1);
        _window.ImportBrowserFrame(BrowserLayer.Page, 0, new WindowsBrowserFrame(new D3D11SharedTexture(BrowserTexture)), CefColorType.Bgra8888, 80, 60);
        Present(toScreen: false);

        _angle.DestroyedImages.Should().Equal(first);
        _angle.ImportedTextures.Should().HaveCount(2);
        _angle.ImportedTextures[1].Should().Be(LastDrawnPicture);
    }

    [Fact]
    public void AFrameIsSignalledAsTheNextNumberAndReadOnTheImportDevice()
    {
        using TestLayer t = Fake();
        Open();

        _window.SignalFrame(4);

        Draw.CreatedSharedFences.Single().Signals.Should().Equal(5UL);
        _window.CompletedFrames.Should().Be(5);
    }

    [Fact]
    public void EndingDrawingReleasesTheBindingsAndWaitsOnce()
    {
        using TestLayer t = Fake();
        Open();
        ImportPage(0);
        _window.BeginDrawing();
        Present(toScreen: false);

        _window.EndDrawing();
        _window.EndDrawing();

        _angle.DestroyedImages.Should().Equal(_angle.Images.Single());
        _skia.FlushesAndWaits.Should().Be(1);
        _angle.CurrentSurfaces[^1].Should().Be(0);
    }

    [Fact]
    public void ClosingReleasesTheFenceThePicturesBothDevicesAndTheWindow()
    {
        using TestLayer t = Fake();
        Open();
        ImportPage(0);

        _window.Close();

        Draw.CreatedSharedFences.Single().IsDisposed.Should().BeTrue();
        Import.OpenedSharedFences.Single().IsDisposed.Should().BeTrue();
        Import.Created.Single().IsDisposed.Should().BeTrue();
        Draw.Opened.Single().IsDisposed.Should().BeTrue();
        Import.IsDisposed.Should().BeTrue();
        Draw.IsDisposed.Should().BeTrue();
        _window.IsOpen.Should().BeFalse();
        _window.ReleaseFailed.Should().BeFalse();
        _window.CompletedFrames.Should().Be(0);
    }

    private TestLayer Fake() => _gpu.Use(TestLookup.Begin(Unfaked.Production)).Use<IAngle>(_angle).Use<ISkiaGpu>(_skia);

    private void Open() => _window.Open(64, 48, new CallbackFailures());

    private void ImportPage(int picture) =>
        _window.ImportBrowserFrame(BrowserLayer.Page, picture, new WindowsBrowserFrame(new D3D11SharedTexture(BrowserTexture)), CefColorType.Bgra8888, 64, 48);

    private void Present(bool toScreen)
    {
        SKSizeI size = _window.PixelSize;
        var layout = new SceneLayout(_scene, _window.PointSize, SKRect.Create(size.Width, size.Height), size, null, new PictureSource(0, SKRect.Create(64, 48)), null, default, OrbPose.AtRest(OrbLook.Idle));
        _window.Present(0, in layout, toScreen);
    }
}
