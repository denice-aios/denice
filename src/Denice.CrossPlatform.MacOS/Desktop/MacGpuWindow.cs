// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.MacOS.Hardware.Desktop;
using Denice.CrossPlatform.MacOS.Hardware.Recording;
using Denice.CrossPlatform.MacOS.Native;
using Denice.Desktop.Browser;
using Denice.Desktop.Frames;
using Denice.Desktop.Recording;
using SkiaSharp;
using Xilium.CefGlue;

namespace Denice.CrossPlatform.MacOS.Desktop;

/// <summary>
/// The macOS desktop window: the Cocoa event loop and autorelease pools, and the Metal compositor that draws the core's
/// <see cref="SceneLayout"/> into the encoder-aligned drawable and copies the presented frame into the encoder's buffers.
/// Every GPU, Metal and window call goes through <see cref="IMetalWindow"/>, and every AppKit call through
/// <see cref="IAppKitApplication"/>, so this logic runs against fakes on any machine.
/// </summary>
internal sealed class MacGpuWindow : IDesktopWindow
{
    /// <summary>The initial scene width in pixels.</summary>
    internal const int Width = OrbScene.Width;

    /// <summary>The initial scene height in pixels.</summary>
    internal const int Height = OrbScene.Height;

    private const string Title = "DENICE — Native GPU Prototype";
    private static readonly SKColor SceneBackground = new(5, 8, 18);
    private readonly IMetalWindow _gpu;
    private readonly IAppKitApplication _cocoa;
    private readonly nint _lifetimePool;
    private readonly SKSurface _scene;
    private readonly SKSurface _recording;
    private SKSurface? _page;
    private SKSizeI _pageSize;
    private SKSurface? _popup;
    private SKSizeI _popupSize;
    private readonly Dictionary<int, (SKSurface Surface, SKSizeI Size)> _tabs = [];
    private SKSurface? _presentation;
    private SKSizeI _presentationSize;
    private bool _disposed;

    private MacGpuWindow(IMetalWindow gpu, IAppKitApplication cocoa, nint lifetimePool)
    {
        _gpu = gpu;
        _cocoa = cocoa;
        _lifetimePool = lifetimePool;
        _scene = gpu.CreateSurface(Width, Height);
        WindowGeometry geometry = gpu.Geometry;
        RecordingWidth = EncoderAlignedPixels(geometry.Width, geometry.BackingScale);
        RecordingHeight = EncoderAlignedPixels(geometry.Height, geometry.BackingScale);
        _recording = gpu.CreateSurface(RecordingWidth, RecordingHeight);
        Denice.Desktop.Spike.SpikeTabs.Current?.SetClickInjector((sx, sy, up) =>
        {
            WindowGeometry g = _gpu.Geometry;
            SKRect fit = OrbScene.AspectFit(OrbScene.Width, OrbScene.Height, (float)g.Width, (float)g.Height);
            double wx = fit.Left + (sx * fit.Width / OrbScene.Width);
            double wyTop = fit.Top + (sy * fit.Height / OrbScene.Height);
            _gpu.PostMouse(wx, g.Height - wyTop, up);
        });
    }

    /// <inheritdoc />
    public bool IsOpen => _gpu.IsVisible && !_cocoa.QuitRequested;

    /// <inheritdoc />
    public SKSizeI PixelSize
    {
        get
        {
            WindowGeometry geometry = _gpu.Geometry;
            return new SKSizeI(EncoderAlignedPixels(geometry.Width, geometry.BackingScale), EncoderAlignedPixels(geometry.Height, geometry.BackingScale));
        }
    }

    /// <inheritdoc />
    public string Renderer => "Metal";

    /// <inheritdoc />
    public bool ReleaseFailed => false;

    /// <summary>Gets the initial drawable pixel width, aligned to an even codec dimension.</summary>
    internal int RecordingWidth { get; }

    /// <summary>Gets the initial drawable pixel height, aligned to an even codec dimension.</summary>
    internal int RecordingHeight { get; }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _gpu.WaitForGpu();
        _presentation?.Dispose();
        _popup?.Dispose();
        _page?.Dispose();
        foreach ((SKSurface surface, SKSizeI _) in _tabs.Values)
        {
            surface.Dispose();
        }

        _recording.Dispose();
        _scene.Dispose();
        _gpu.Dispose();
        _cocoa.ReleasePool(_lifetimePool);
    }

    /// <inheritdoc />
    public IDisposable BeginIteration() => new Pool(_cocoa);

    /// <inheritdoc />
    public void PumpEvents(IPlatformBrowser browser)
    {
        ArgumentNullException.ThrowIfNull(browser);
        while (_cocoa.NextEvent() is var evt && evt != 0)
        {
            HandleEvent(evt, browser);
            _cocoa.SendEvent(evt);
        }

        _cocoa.UpdateWindows();
    }

    /// <inheritdoc />
    public SKSurface CreateSurface(int width, int height) => _gpu.CreateSurface(width, height);

    /// <inheritdoc />
    public void ImportBrowserFrame(BrowserLayer layer, scoped in BrowserGpuBuffer buffer, int format, int width, int height)
    {
        if (buffer.IsNativePixmap || buffer.SharedTexture == 0)
        {
            throw new BrowserFrameException("The macOS compositor requires a borrowed IOSurface.");
        }

        SKColorType colorType = (CefColorType)format switch
        {
            CefColorType.Bgra8888 => SKColorType.Bgra8888,
            CefColorType.Rgba8888 => SKColorType.Rgba8888,
            _ => throw new BrowserFrameException($"Unsupported Chromium GPU color format {format}."),
        };
        var size = new SKSizeI(width, height);
        SKSurface target = layer == BrowserLayer.Popup ? Layer(ref _popup, ref _popupSize, size) : Layer(ref _page, ref _pageSize, size);

        // The borrowed IOSurface may be reused as soon as this callback returns; the GPU window waits for the copy.
        _gpu.DrawFromSharedSurface(buffer.SharedTexture, colorType, width, height, image =>
        {
            target.Canvas.Clear(SKColors.Transparent);
            target.Canvas.DrawImage(image, 0, 0, SKSamplingOptions.Default);
            target.Flush();
        });
    }

    /// <inheritdoc />
    public void ImportTabFrame(int tab, scoped in BrowserGpuBuffer buffer, int format, int width, int height)
    {
        if (buffer.IsNativePixmap || buffer.SharedTexture == 0)
        {
            throw new BrowserFrameException("The macOS compositor requires a borrowed IOSurface.");
        }

        SKColorType colorType = (CefColorType)format switch
        {
            CefColorType.Bgra8888 => SKColorType.Bgra8888,
            CefColorType.Rgba8888 => SKColorType.Rgba8888,
            _ => throw new BrowserFrameException($"Unsupported Chromium GPU color format {format}."),
        };
        var size = new SKSizeI(width, height);
        SKSurface? surface = _tabs.TryGetValue(tab, out var existing) ? existing.Surface : null;
        SKSizeI current = existing.Size;
        SKSurface target = Layer(ref surface, ref current, size);
        _tabs[tab] = (target, current);
        _gpu.DrawFromSharedSurface(buffer.SharedTexture, colorType, width, height, image =>
        {
            target.Canvas.Clear(SKColors.Transparent);
            target.Canvas.DrawImage(image, 0, 0, SKSamplingOptions.Default);
            target.Flush();
        });
    }

    /// <inheritdoc />
    public void Present(double seconds, in SceneLayout layout)
    {
        SKCanvas canvas = _scene.Canvas;
        canvas.Clear(SceneBackground);
        layout.Scene.Draw(canvas, seconds);
        if (layout.PageSource is { } pageSource && _page is not null)
        {
            using SKImage page = _page.Snapshot();
            canvas.DrawImage(page, pageSource, OrbScene.Bounds, SKSamplingOptions.Default);
        }

        // SPIKE: each embedded view draws its tab's layer at the view's rectangle, clipped to it, over the main page.
        if (layout.Embedded is { } embedded)
        {
            foreach (var draw in embedded)
            {
                if (_tabs.TryGetValue(draw.Tab, out var tab))
                {
                    using SKImage image = tab.Surface.Snapshot();
                    canvas.Save();
                    canvas.ClipRect(draw.Destination);
                    canvas.DrawImage(image, draw.Source, draw.Destination, new SKSamplingOptions(SKFilterMode.Linear));
                    canvas.Restore();
                }
            }
        }

        if (layout.PopupSource is { } popupSource && _popup is not null)
        {
            using SKImage popup = _popup.Snapshot();
            canvas.DrawImage(popup, popupSource, layout.PopupDestination, SKSamplingOptions.Default);
        }

        _scene.Flush();
        SKSizeI size = PixelSize;
        SKRect sceneDestination = layout.SceneDestination;
        _ = _gpu.Present(size.Width, size.Height, destination =>
        {
            SKSurface presentation = PresentationSurface(size);
            presentation.Canvas.Clear(SKColors.Black);
            using (SKImage scene = _scene.Snapshot())
            {
                presentation.Canvas.DrawImage(scene, sceneDestination, SKSamplingOptions.Default);
            }

            using SKImage presented = presentation.Snapshot();
            destination.DrawImage(presented, 0, 0, SKSamplingOptions.Default);
        });
    }

    /// <inheritdoc />
    public void ShowStatus(string message) => _gpu.SetTitle(message);

    /// <summary>Opens the GPU window on screen, in an autorelease pool that lives as long as the window.</summary>
    /// <param name="cocoa">The Cocoa application's event loop.</param>
    /// <returns>The window.</returns>
    internal static MacGpuWindow Create(IAppKitApplication cocoa)
    {
        ArgumentNullException.ThrowIfNull(cocoa);
        nint pool = cocoa.CreatePool();
        try
        {
            return new MacGpuWindow(MetalWindow.Create(Title, Width, Height), cocoa, pool);
        }
        catch
        {
            cocoa.ReleasePool(pool);
            throw;
        }
    }

    /// <summary>Composes over the given GPU window, which this window then owns, in an autorelease pool that lives as long as it.</summary>
    /// <param name="gpu">The GPU window.</param>
    /// <param name="cocoa">The Cocoa application's event loop.</param>
    /// <returns>The window.</returns>
    internal static MacGpuWindow Create(IMetalWindow gpu, IAppKitApplication cocoa)
    {
        ArgumentNullException.ThrowIfNull(gpu);
        ArgumentNullException.ThrowIfNull(cocoa);
        return new MacGpuWindow(gpu, cocoa, cocoa.CreatePool());
    }

    /// <summary>Converts a size in points to the even pixel dimension the drawable and the H.264 encoder share.</summary>
    /// <param name="points">The size in points.</param>
    /// <param name="backingScale">The pixels per point.</param>
    /// <returns>The even pixel dimension.</returns>
    internal static int EncoderAlignedPixels(double points, double backingScale)
    {
        // H.264 chroma dimensions must be even; the drawable uses the same aligned size as recording.
        return EncoderSize.Even(checked((int)Math.Ceiling(points * backingScale)));
    }

    /// <summary>Reads the last presented frame, aspect-fit to the recording size, as BGRA pixels.</summary>
    /// <param name="destination">The BGRA pixel destination.</param>
    /// <param name="stride">The destination bytes per row.</param>
    internal void ReadFrame(nint destination, int stride)
    {
        SKImage presentation = SnapshotPresentation();
        using (presentation)
        {
            DrawAspectFit(_recording.Canvas, presentation, RecordingWidth, RecordingHeight);
        }

        if (!_recording.ReadPixels(new SKImageInfo(RecordingWidth, RecordingHeight, SKColorType.Bgra8888, SKAlphaType.Premul), destination, stride, 0, 0))
        {
            throw new IOException("Cannot read the composed GPU frame for recording.");
        }
    }

    /// <summary>Copies the last presented frame directly into the encoder's GPU-backed buffer.</summary>
    /// <param name="pixelBuffer">The encoder-owned buffer.</param>
    internal void CopyRecordingFrame(IPixelBuffer pixelBuffer)
    {
        ArgumentNullException.ThrowIfNull(pixelBuffer);
        using SKImage presentation = SnapshotPresentation();
        _gpu.DrawToSharedSurface(pixelBuffer.Surface, RecordingWidth, RecordingHeight, target => DrawAspectFit(target, presentation, RecordingWidth, RecordingHeight));
    }

    /// <summary>Maps a Cocoa mouse event in this window to the page's logical coordinates and forwards it to the browser.</summary>
    /// <param name="evt">The Cocoa input event.</param>
    /// <param name="browser">The browser receiving page input.</param>
    internal void HandleEvent(nint evt, IPlatformBrowser browser)
    {
        ArgumentNullException.ThrowIfNull(browser);
        int type = _gpu.EventType(evt);
        if (!_gpu.OwnsEvent(evt) || !TryPageLocation(evt, out SKPointI location))
        {
            return;
        }

        switch (type)
        {
            case 1:
            case 2:
            case 3:
            case 4:
            case 25:
            case 26:
                browser.MouseClick(location.X, location.Y, type switch { 3 or 4 => 2, 25 or 26 => 1, _ => 0 }, type is 2 or 4 or 26, _gpu.ClickCount(evt));
                break;
            case 5:
            case 6:
            case 7:
            case 27:
                browser.MouseMove(location.X, location.Y, false);
                break;
        }
    }

    private static void DrawAspectFit(SKCanvas canvas, SKImage image, int width, int height)
    {
        canvas.Clear(SKColors.Black);
        canvas.DrawImage(image, OrbScene.AspectFit(image.Width, image.Height, width, height), SKSamplingOptions.Default);
    }

    private bool TryPageLocation(nint evt, out SKPointI location)
    {
        // Cocoa's origin is the bottom left.
        WindowPoint point = _gpu.EventLocation(evt);
        WindowGeometry bounds = _gpu.Geometry;
        return OrbScene.TryToScene(point.X, bounds.Height - point.Y, bounds.Width, bounds.Height, out location);
    }

    private SKImage SnapshotPresentation() =>
        (_presentation ?? throw new IOException("No completed window frame is available for recording.")).Snapshot();

    private SKSurface PresentationSurface(SKSizeI size) => Layer(ref _presentation, ref _presentationSize, size);

    /// <summary>Returns the surface at the given size, replacing it when the size changed.</summary>
    private SKSurface Layer(ref SKSurface? surface, ref SKSizeI current, SKSizeI size)
    {
        if (surface is not null && current == size)
        {
            return surface;
        }

        surface?.Dispose();
        surface = null;
        surface = _gpu.CreateSurface(size.Width, size.Height);
        current = size;
        return surface;
    }

    /// <summary>One loop iteration's autorelease pool.</summary>
    private sealed class Pool : IDisposable
    {
        private readonly IAppKitApplication _cocoa;
        private readonly nint _pool;

        internal Pool(IAppKitApplication cocoa)
        {
            _cocoa = cocoa;
            _pool = cocoa.CreatePool();
        }

        public void Dispose() => _cocoa.ReleasePool(_pool);
    }
}
