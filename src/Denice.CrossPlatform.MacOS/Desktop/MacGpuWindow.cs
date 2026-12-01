// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.MacOS.Hardware.Desktop;
using Denice.CrossPlatform.MacOS.Hardware.Recording;
using Denice.CrossPlatform.MacOS.Native;
using Denice.Desktop.Browser;
using Denice.Desktop.Frames;
using Denice.Desktop.Recording;
using Denice.Desktop.Spike;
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
    private readonly Dictionary<int, TabLayer> _tabs = [];
    private TabLayer? _frozen;
    private SKSurface? _frost;
    private SKSizeI _frostSize;
    private SKSurface? _frostSource;
    private SKSizeI _frostSourceSize;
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
        Denice.Desktop.Spike.SpikeDisplay.Current?.AttachWindow(new SpikeInput(this));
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
        foreach (TabLayer tab in _tabs.Values)
        {
            tab.Surface.Dispose();
        }

        _frozen?.Surface.Dispose();
        _frost?.Dispose();
        _frostSource?.Dispose();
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

            // SPIKE: keys for this window go to the browsers only; AppKit would beep at a view that takes no keys.
            if (Denice.Desktop.Spike.SpikeDisplay.Current is not null && _gpu.EventType(evt) is 10 or 11 && _gpu.OwnsEvent(evt))
            {
                continue;
            }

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
    public void ImportTabFrame(int tab, scoped in BrowserGpuBuffer buffer, int format, int width, int height, SKRect visible)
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
        SKSurface? surface = _tabs.TryGetValue(tab, out TabLayer? existing) ? existing.Surface : null;
        SKSizeI current = existing?.Size ?? default;
        SKSurface target = Layer(ref surface, ref current, size);
        _tabs[tab] = new TabLayer(target, current, visible);
        _gpu.DrawFromSharedSurface(buffer.SharedTexture, colorType, width, height, image =>
        {
            target.Canvas.Clear(SKColors.Transparent);
            target.Canvas.DrawImage(image, 0, 0, SKSamplingOptions.Default);
            target.Flush();
        });
    }

    /// <inheritdoc />
    public void FreezeTab(int tab)
    {
        if (!_tabs.TryGetValue(tab, out TabLayer? layer))
        {
            return;
        }

        SKSurface? surface = _frozen?.Surface;
        SKSizeI current = _frozen?.Size ?? default;
        SKSurface target = Layer(ref surface, ref current, layer.Size);
        target.Canvas.Clear(SKColors.Transparent);
        using (SKImage image = layer.Surface.Snapshot())
        {
            target.Canvas.DrawImage(image, 0, 0, SKSamplingOptions.Default);
        }

        target.Flush();
        _frozen = new TabLayer(target, current, layer.Visible);
    }

    /// <inheritdoc />
    public void Present(double seconds, in SceneLayout layout)
    {
        SKCanvas canvas = _scene.Canvas;
        canvas.Clear(SceneBackground);
        layout.Scene.Draw(canvas, seconds);
        if (layout.Display is { } display)
        {
            DrawFrost(canvas, display);
        }

        using SKImage? page = layout.PageSource.HasValue ? _page?.Snapshot() : null;
        if (layout.PageSource is { } pageSource && page is not null)
        {
            canvas.DrawImage(page, pageSource, OrbScene.Bounds, SKSamplingOptions.Default);
        }

        if (layout.Display is { } shown)
        {
            DrawDisplay(canvas, shown, page);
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
        if (type is 10 or 11 && _gpu.OwnsEvent(evt) && Denice.Desktop.Spike.SpikeDisplay.Current is { } spike)
        {
            (int keyCode, string characters, string unmodified, int flags) = _gpu.KeyInfo(evt);
            spike.Key(type == 10, keyCode, characters, unmodified, flags);
            return;
        }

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

    /// <summary>SPIKE: the frost: the GPU scene under the browser box, blurred 14 px and saturated 1.2 (the mock-up's backdrop-filter).</summary>
    private void DrawFrost(SKCanvas canvas, DisplayDraw display)
    {
        // The blur works on a quarter-size copy of only the scene under the browser box (plus the blur's reach), so it
        // costs the GPU little: a full-size blur every frame starved Chromium's own GPU work (10 page frames instead of
        // 109 in the same run). A 14 px blur of a quarter-size copy is the same picture at sigma 3.5.
        const float Scale = 4;
        const float Sigma = 14;
        SKRect reach = SKRect.Inflate(display.Browser, Sigma * 3, Sigma * 3);
        if (!reach.IntersectsWith(OrbScene.Bounds))
        {
            return;
        }

        reach.Intersect(OrbScene.Bounds);
        var size = new SKSizeI((int)Math.Ceiling(reach.Width / Scale), (int)Math.Ceiling(reach.Height / Scale));
        SKSurface small = Layer(ref _frost, ref _frostSize, size);
        float s = 1.2f;
        float[] saturate =
        [
            0.213f + (0.787f * s), 0.715f - (0.715f * s), 0.072f - (0.072f * s), 0, 0,
            0.213f - (0.213f * s), 0.715f + (0.285f * s), 0.072f - (0.072f * s), 0, 0,
            0.213f - (0.213f * s), 0.715f - (0.715f * s), 0.072f + (0.928f * s), 0, 0,
            0, 0, 0, 1, 0,
        ];
        using (SKImage scene = _scene.Snapshot())
        using (SKImageFilter blur = SKImageFilter.CreateBlur(Sigma / Scale, Sigma / Scale, SKShaderTileMode.Clamp))
        using (SKColorFilter color = SKColorFilter.CreateColorMatrix(saturate))
        using (SKImageFilter filter = SKImageFilter.CreateColorFilter(color, blur))
        using (var paint = new SKPaint { ImageFilter = filter })
        using (SKImage reduced = DownSample(scene, reach, size))
        {
            small.Canvas.Clear(SKColors.Transparent);
            small.Canvas.DrawImage(reduced, 0, 0, paint);
        }

        using SKImage frost = small.Snapshot();
        using var draw = new SKPaint { Color = SKColors.White.WithAlpha((byte)Math.Round(255 * Math.Clamp(display.Opacity, 0, 1))) };
        canvas.Save();
        canvas.ClipRoundRect(new SKRoundRect(display.Browser, display.Radius), SKClipOperation.Intersect, antialias: true);
        canvas.DrawImage(frost, SKRect.Create(reach.Width / Scale, reach.Height / Scale), reach, new SKSamplingOptions(SKFilterMode.Linear), draw);
        canvas.Restore();
    }

    private SKImage DownSample(SKImage scene, SKRect reach, SKSizeI size)
    {
        SKSurface target = Layer(ref _frostSource, ref _frostSourceSize, size);
        target.Canvas.Clear(SKColors.Transparent);
        target.Canvas.DrawImage(scene, reach, SKRect.Create(reach.Width / 4, reach.Height / 4), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None));
        return target.Snapshot();
    }

    /// <summary>SPIKE: the active tab (and, during a transition, the page leaving) inside the view, then the progress line over it.</summary>
    private void DrawDisplay(SKCanvas canvas, DisplayDraw display, SKImage? page)
    {
        SKRect inner = SKRect.Inflate(display.Browser, -display.Border, -display.Border);
        canvas.Save();
        canvas.ClipRoundRect(new SKRoundRect(inner, Math.Max(0, display.Radius - display.Border)), SKClipOperation.Intersect, antialias: true);
        canvas.ClipRect(display.View);
        foreach (LayerDraw layer in display.Layers)
        {
            TabLayer? source = layer.Tab == LayerDraw.Frozen ? _frozen : _tabs.GetValueOrDefault(layer.Tab);
            float alpha = Math.Clamp(layer.Alpha * display.Opacity, 0, 1);
            if (source is null || alpha <= 0)
            {
                continue;
            }

            using SKImage image = source.Surface.Snapshot();
            using var paint = new SKPaint { Color = SKColors.White.WithAlpha((byte)Math.Round(255 * alpha)) };
            var destination = SKRect.Create(display.View.Left + layer.Dx, display.View.Top, source.Visible.Width, source.Visible.Height);
            canvas.DrawImage(image, source.Visible, destination, new SKSamplingOptions(SKFilterMode.Linear), paint);
        }

        canvas.Restore();
        if (page is not null && display.Overlay.Width > 0 && display.Overlay.Height > 0)
        {
            canvas.DrawImage(page, display.Overlay, display.Overlay, SKSamplingOptions.Default);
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

    /// <summary>SPIKE: an embedded tab's layer, or the frozen copy of one.</summary>
    private sealed record TabLayer(SKSurface Surface, SKSizeI Size, SKRect Visible);

    /// <summary>SPIKE: posts input into this app's own Cocoa queue at scene points, and sets the app's appearance.</summary>
    private sealed class SpikeInput(MacGpuWindow owner) : ISpikeWindow
    {
        public void PostMouse(double sceneX, double sceneY, MouseKind kind)
        {
            WindowGeometry g = owner._gpu.Geometry;
            SKRect fit = OrbScene.AspectFit(OrbScene.Width, OrbScene.Height, (float)g.Width, (float)g.Height);
            double x = fit.Left + (sceneX * fit.Width / OrbScene.Width);
            double yTop = fit.Top + (sceneY * fit.Height / OrbScene.Height);
            owner._gpu.PostMouse(x, g.Height - yTop, kind switch { MouseKind.Down => 1, MouseKind.Up => 2, _ => 5 });
        }

        public void PostKey(char character)
        {
            (int code, bool shift, char unmodified) = KeyCodes.Mac(character);
            nuint flags = shift ? 1u << 17 : 0;
            owner._gpu.PostKey(true, (ushort)code, character.ToString(), unmodified.ToString(), flags);
            owner._gpu.PostKey(false, (ushort)code, character.ToString(), unmodified.ToString(), flags);
        }

        public void SetAppearance(string mode) => owner._gpu.SetAppearance(mode);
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
