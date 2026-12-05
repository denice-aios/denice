// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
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
/// <see cref="SceneLayout"/> (the window's content in points, at its backing scale) into the encoder-aligned drawable and copies the presented frame into the encoder's buffers.
/// Every GPU, Metal and window call goes through <see cref="IMetalWindow"/> on this window's
/// <see cref="MetalWindowState"/>, and every AppKit call through <see cref="IAppKitApplication"/>, each got from the lookup
/// where it is used, so this logic runs against fakes on any machine. AppKit stays on the main thread:
/// <see cref="Present"/> and the recording's copies run on the frames thread and touch only Metal, the layer's drawables and
/// Skia, never the window's geometry or title.
/// </summary>
internal sealed class MacGpuWindow : IDesktopWindow
{
    /// <summary>The window's initial content width in points.</summary>
    internal const int Width = OrbScene.Width;

    /// <summary>The window's initial content height in points.</summary>
    internal const int Height = OrbScene.Height;

    private const string Title = "DENICE — Native GPU Prototype";
    private static readonly SKColor SceneBackground = new(5, 8, 18);
    private readonly MetalWindowState _gpu;
    private readonly nint _lifetimePool;
    private readonly IDisposable _timely;
    private readonly SKSurface _recording;
    private SKSurface? _page;
    private SKSizeI _pageSize;
    private SKSurface? _popup;
    private SKSizeI _popupSize;
    private SKSurface? _presentation;
    private SKSizeI _presentationSize;
    private bool _disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="MacGpuWindow"/> class: opens the GPU window on screen, in an
    /// autorelease pool that lives as long as the window. Made only in the assembly's Register method.
    /// </summary>
    internal MacGpuWindow()
    {
        IAppKitApplication cocoa = ServiceLookup.Get<IAppKitApplication>();
        nint pool = cocoa.CreatePool();
        try
        {
            IMetalWindow gpu = ServiceLookup.Get<IMetalWindow>();
            _gpu = gpu.Open(Title, Width, Height);
            _lifetimePool = pool;
            WindowGeometry geometry = gpu.Geometry(_gpu);
            RecordingWidth = EncoderAlignedPixels(geometry.Width, geometry.BackingScale);
            RecordingHeight = EncoderAlignedPixels(geometry.Height, geometry.BackingScale);
            _recording = gpu.CreateSurface(_gpu, RecordingWidth, RecordingHeight);

            // Held while the window is open: macOS keeps the desktop's timers, and Chromium's, on time (no App Nap).
            _timely = cocoa.BeginTimelyActivity("DENICE draws and animates its window in real time");
        }
        catch
        {
            cocoa.ReleasePool(pool);
            throw;
        }
    }

    /// <inheritdoc />
    public bool IsOpen => ServiceLookup.Get<IMetalWindow>().IsVisible(_gpu) && !ServiceLookup.Get<IAppKitApplication>().QuitRequested;

    /// <inheritdoc />
    public SKSizeI PixelSize
    {
        get
        {
            WindowGeometry geometry = ServiceLookup.Get<IMetalWindow>().Geometry(_gpu);
            return new SKSizeI(EncoderAlignedPixels(geometry.Width, geometry.BackingScale), EncoderAlignedPixels(geometry.Height, geometry.BackingScale));
        }
    }

    /// <inheritdoc />
    public SKSizeI PointSize
    {
        get
        {
            WindowGeometry geometry = ServiceLookup.Get<IMetalWindow>().Geometry(_gpu);
            return new SKSizeI((int)Math.Round(geometry.Width), (int)Math.Round(geometry.Height));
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
        IMetalWindow gpu = ServiceLookup.Get<IMetalWindow>();
        gpu.WaitForGpu(_gpu);
        _presentation?.Dispose();
        _popup?.Dispose();
        _page?.Dispose();
        _recording.Dispose();
        gpu.Close(_gpu);
        _timely.Dispose();
        ServiceLookup.Get<IAppKitApplication>().ReleasePool(_lifetimePool);
    }

    /// <inheritdoc />
    public IDisposable BeginIteration() => new Pool();

    /// <inheritdoc />
    /// <remarks>Metal is not bound to a thread: the scope is the calling thread's autorelease pool, which the frames thread needs for each drawable.</remarks>
    public IDisposable UseGpu() => new Pool();

    /// <inheritdoc />
    public void PumpEvents(IPlatformBrowser browser)
    {
        ArgumentNullException.ThrowIfNull(browser);
        IAppKitApplication cocoa = ServiceLookup.Get<IAppKitApplication>();
        while (cocoa.NextEvent() is var evt && evt != 0)
        {
            HandleEvent(evt, browser);
            cocoa.SendEvent(evt);
        }

        cocoa.UpdateWindows();
    }

    /// <inheritdoc />
    public SKSurface CreateSurface(int width, int height) => ServiceLookup.Get<IMetalWindow>().CreateSurface(_gpu, width, height);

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
        ServiceLookup.Get<IMetalWindow>().DrawFromSharedSurface(_gpu, buffer.SharedTexture, colorType, width, height, image =>
        {
            target.Canvas.Clear(SKColors.Transparent);
            target.Canvas.DrawImage(image, 0, 0, SKSamplingOptions.Default);
            target.Flush();
        });
    }

    /// <inheritdoc />
    public void Present(double seconds, in SceneLayout layout)
    {
        SKSizeI size = layout.PixelSize;
        SceneLayout frame = layout;
        _ = ServiceLookup.Get<IMetalWindow>().Present(_gpu, size.Width, size.Height, destination =>
        {
            SKSurface presentation = PresentationSurface(size);
            Compose(presentation.Canvas, seconds, frame);
            presentation.Flush();
            using SKImage presented = presentation.Snapshot();
            destination.DrawImage(presented, 0, 0, SKSamplingOptions.Default);
        });
    }

    /// <inheritdoc />
    public void ShowStatus(string message) => ServiceLookup.Get<IMetalWindow>().SetTitle(_gpu, message);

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
    internal void CopyRecordingFrame(PixelBufferState pixelBuffer)
    {
        ArgumentNullException.ThrowIfNull(pixelBuffer);
        using SKImage presentation = SnapshotPresentation();
        ServiceLookup.Get<IMetalWindow>().DrawToSharedSurface(_gpu, ServiceLookup.Get<IPixelBuffer>().Surface(pixelBuffer), RecordingWidth, RecordingHeight, target => DrawAspectFit(target, presentation, RecordingWidth, RecordingHeight));
    }

    /// <summary>Maps a Cocoa mouse event in this window to the page's logical coordinates and forwards it to the browser.</summary>
    /// <param name="evt">The Cocoa input event.</param>
    /// <param name="browser">The browser receiving page input.</param>
    internal void HandleEvent(nint evt, IPlatformBrowser browser)
    {
        ArgumentNullException.ThrowIfNull(browser);
        IMetalWindow gpu = ServiceLookup.Get<IMetalWindow>();
        int type = gpu.EventType(evt);
        if (!gpu.OwnsEvent(_gpu, evt) || !TryPageLocation(evt, out SKPointI location))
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
                browser.MouseClick(location.X, location.Y, type switch { 3 or 4 => 2, 25 or 26 => 1, _ => 0 }, type is 2 or 4 or 26, gpu.ClickCount(evt));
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
        // Cocoa's origin is the bottom left; its event locations are in points.
        IMetalWindow gpu = ServiceLookup.Get<IMetalWindow>();
        WindowPoint point = gpu.EventLocation(evt);
        WindowGeometry bounds = gpu.Geometry(_gpu);
        return OrbScene.TryToScene(point.X, bounds.Height - point.Y, bounds.Width, bounds.Height, PointSize, out location);
    }

    /// <summary>Draws the orb in its slot, the page over the scene and a shown popup, mapped onto the canvas's pixel size.</summary>
    private void Compose(SKCanvas canvas, double seconds, in SceneLayout layout)
    {
        canvas.Clear(SceneBackground);
        canvas.Save();
        layout.MapScene(canvas);
        layout.DrawOrb(canvas, seconds);
        if (layout.PageSource is { } pageSource && _page is not null)
        {
            using SKImage page = _page.Snapshot();
            canvas.DrawImage(page, pageSource, layout.SceneBounds, SKSamplingOptions.Default);
        }

        if (layout.PopupSource is { } popupSource && _popup is not null)
        {
            using SKImage popup = _popup.Snapshot();
            canvas.DrawImage(popup, popupSource, layout.PopupDestination, SKSamplingOptions.Default);
        }

        canvas.Restore();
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
        surface = ServiceLookup.Get<IMetalWindow>().CreateSurface(_gpu, size.Width, size.Height);
        current = size;
        return surface;
    }

    /// <summary>One loop iteration's autorelease pool.</summary>
    private sealed class Pool : IDisposable
    {
        private readonly nint _pool = ServiceLookup.Get<IAppKitApplication>().CreatePool();

        public void Dispose() => ServiceLookup.Get<IAppKitApplication>().ReleasePool(_pool);
    }
}
