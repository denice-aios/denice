// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.CrossPlatform.Failures;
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
/// Each thread has its own Metal queue and Skia context (frame-ownership design, approved by Tim on 2026-12-05): the main
/// thread copies Chromium's IOSurfaces into the layers' pictures on the import queue and waits for that copy only; the
/// frames thread draws the pictures, presents and copies the recording on the window's draw queue, and signals a shared
/// event with each frame's number after its work, which <see cref="CompletedFrames"/> reads without waiting. Every GPU,
/// Metal and window call goes through <see cref="IMetalWindow"/> on this window's <see cref="MetalWindowState"/>, and every
/// AppKit call through <see cref="IAppKitApplication"/>, each got from the lookup where it is used, so this logic runs
/// against fakes on any machine. AppKit stays on the main thread: <see cref="Present"/> and the recording's copies run on
/// the frames thread, each in its own autorelease pool, and touch only Metal, the layer's drawables and Skia, never the
/// window's geometry or title. The one registered window opens on screen in <see cref="Open"/> and releases everything
/// native in <see cref="Close"/>, after which it may open again.
/// </summary>
internal sealed class MacGpuWindow : IDesktopWindow
{
    /// <summary>The window's initial content width in points.</summary>
    internal const int Width = OrbScene.Width;

    /// <summary>The window's initial content height in points.</summary>
    internal const int Height = OrbScene.Height;

    private const string Title = "DENICE — Native GPU Prototype";
    private readonly MetalPicture?[] _page = new MetalPicture?[LayerPictures.Count];
    private readonly MetalPicture?[] _popup = new MetalPicture?[LayerPictures.Count];
    private MetalWindowState? _gpu;
    private MetalImportState? _import;
    private MetalSignalState? _signal;
    private nint _lifetimePool;
    private IDisposable? _timely;
    private SKSurface? _recording;
    private SKSurface? _presentation;
    private SKSizeI _presentationSize;

    /// <summary>
    /// Initializes a new instance of the <see cref="MacGpuWindow"/> class, not yet open; nothing native exists until
    /// <see cref="Open"/>. Made only in the assembly's Register method.
    /// </summary>
    internal MacGpuWindow()
    {
    }

    /// <inheritdoc />
    public bool IsOpen => _gpu is { } gpu && ServiceLookup.Get<IMetalWindow>().IsVisible(gpu) && !ServiceLookup.Get<IAppKitApplication>().QuitRequested;

    /// <inheritdoc />
    public SKSizeI PixelSize
    {
        get
        {
            WindowGeometry geometry = ServiceLookup.Get<IMetalWindow>().Geometry(Gpu);
            return new SKSizeI(EncoderAlignedPixels(geometry.Width, geometry.BackingScale), EncoderAlignedPixels(geometry.Height, geometry.BackingScale));
        }
    }

    /// <inheritdoc />
    public SKSizeI PointSize
    {
        get
        {
            WindowGeometry geometry = ServiceLookup.Get<IMetalWindow>().Geometry(Gpu);
            return new SKSizeI((int)Math.Round(geometry.Width), (int)Math.Round(geometry.Height));
        }
    }

    /// <inheritdoc />
    public string Renderer => "Metal";

    /// <inheritdoc />
    public bool ReleaseFailed => false;

    /// <inheritdoc />
    public long CompletedFrames => _signal is { } signal ? (long)ServiceLookup.Get<IMetalWindow>().SignaledValue(signal) : 0;

    /// <summary>Gets the drawable pixel width the window opened with, aligned to an even codec dimension.</summary>
    internal int RecordingWidth { get; private set; }

    /// <summary>Gets the drawable pixel height the window opened with, aligned to an even codec dimension.</summary>
    internal int RecordingHeight { get; private set; }

    private MetalWindowState Gpu => _gpu ?? throw NotOpen();

    private SKSurface Recording => _recording ?? throw NotOpen();

    private MetalImportState Import => _import ?? throw NotOpen();

    private MetalSignalState Signal => _signal ?? throw NotOpen();

    /// <inheritdoc />
    public void Open(int width, int height, CallbackFailures graphics, TimeSpan browserGpuCopyTimeout)
    {
        if (_gpu is not null)
        {
            throw new InvalidOperationException("The macOS window is already open.");
        }

        // Before any window or CEF: on a Mac whose graphics Chromium's Metal renderer refuses, CEF would end the process
        // with SIGTRAP, so the run ends here with the reason instead.
        BrowserGraphicsCheck.EnsureSupported();
        IAppKitApplication cocoa = ServiceLookup.Get<IAppKitApplication>();
        cocoa.Start();

        // The window lives in an autorelease pool as long as itself.
        nint pool = cocoa.CreatePool();
        IMetalWindow gpu = ServiceLookup.Get<IMetalWindow>();
        MetalWindowState? opened = null;
        try
        {
            opened = gpu.Open(Title, width, height);
            WindowGeometry geometry = gpu.Geometry(opened);
            int recordingWidth = EncoderAlignedPixels(geometry.Width, geometry.BackingScale);
            int recordingHeight = EncoderAlignedPixels(geometry.Height, geometry.BackingScale);
            _recording = gpu.CreateSurface(opened, recordingWidth, recordingHeight);
            RecordingWidth = recordingWidth;
            RecordingHeight = recordingHeight;
            _import = gpu.OpenImport(opened);
            _signal = gpu.CreateSignal(opened);

            // Held while the window is open: macOS keeps the desktop's timers, and Chromium's, on time (no App Nap).
            _timely = cocoa.BeginTimelyActivity("DENICE draws and animates its window in real time");
        }
        catch
        {
            ReleaseGpuObjects(gpu);
            if (opened is not null)
            {
                gpu.Close(opened);
            }

            cocoa.ReleasePool(pool);
            throw;
        }

        _gpu = opened;
        _lifetimePool = pool;
    }

    /// <inheritdoc />
    public void Close()
    {
        if (_gpu is not { } opened)
        {
            return;
        }

        IMetalWindow gpu = ServiceLookup.Get<IMetalWindow>();
        gpu.WaitForGpu(opened);
        ReleaseGpuObjects(gpu);
        gpu.Close(opened);
        _gpu = null;
        _timely?.Dispose();
        _timely = null;
        ServiceLookup.Get<IAppKitApplication>().ReleasePool(_lifetimePool);
        _lifetimePool = 0;
    }

    /// <inheritdoc />
    public void Dispose() => Close();

    /// <inheritdoc />
    public IDisposable BeginIteration() => new Pool();

    /// <inheritdoc />
    /// <remarks>Metal is not bound to a thread: the draw queue and its Skia context are used only by the frames thread from here on.</remarks>
    public void BeginDrawing() => _ = Gpu;

    /// <inheritdoc />
    public void EndDrawing()
    {
        if (_gpu is { } gpu)
        {
            ServiceLookup.Get<IMetalWindow>().WaitForGpu(gpu);
        }
    }

    /// <inheritdoc />
    public void PumpEvents()
    {
        IAppKitApplication cocoa = ServiceLookup.Get<IAppKitApplication>();
        while (cocoa.NextEvent() is var evt && evt != 0)
        {
            HandleEvent(evt, ServiceLookup.Get<IPlatformBrowser>());
            cocoa.SendEvent(evt);
        }

        cocoa.UpdateWindows();
    }

    /// <inheritdoc />
    public SKSurface CreateSurface(int width, int height) => ServiceLookup.Get<IMetalWindow>().CreateSurface(Gpu, width, height);

    /// <inheritdoc />
    public void ImportBrowserFrame(BrowserLayer layer, int picture, scoped in BrowserGpuBuffer buffer, int format, int width, int height)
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

        // The borrowed IOSurface may be reused as soon as this callback returns: the import queue waits for its copy only.
        MetalPicture target = Picture(layer == BrowserLayer.Popup ? _popup : _page, picture, width, height);
        ServiceLookup.Get<IMetalWindow>().CopyToPicture(Gpu, Import, buffer.SharedTexture, colorType, target);
    }

    /// <inheritdoc />
    public void Present(double seconds, in SceneLayout layout, bool toScreen)
    {
        using var pool = new Pool();
        SKSizeI size = layout.PixelSize;
        SKSurface presentation = PresentationSurface(size);
        Compose(presentation.Canvas, seconds, layout);
        presentation.Flush();
        if (!toScreen)
        {
            return;
        }

        _ = ServiceLookup.Get<IMetalWindow>().Present(Gpu, size.Width, size.Height, destination =>
        {
            using SKImage presented = presentation.Snapshot();
            destination.DrawImage(presented, 0, 0, SKSamplingOptions.Default);
        });
    }

    /// <inheritdoc />
    public void SignalFrame(long frame)
    {
        using var pool = new Pool();
        ServiceLookup.Get<IMetalWindow>().Signal(Gpu, Signal, checked((ulong)(frame + 1)));
    }

    /// <inheritdoc />
    public void ShowStatus(string message) => ServiceLookup.Get<IMetalWindow>().SetTitle(Gpu, message);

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
            DrawAspectFit(Recording.Canvas, presentation, RecordingWidth, RecordingHeight);
        }

        if (!Recording.ReadPixels(new SKImageInfo(RecordingWidth, RecordingHeight, SKColorType.Bgra8888, SKAlphaType.Premul), destination, stride, 0, 0))
        {
            throw new IOException("Cannot read the composed GPU frame for recording.");
        }
    }

    /// <summary>
    /// Copies the last drawn frame into the encoder's GPU-backed buffer on the draw queue without waiting; the frame's
    /// signal (<see cref="SignalFrame"/>) says when the copy has finished.
    /// </summary>
    /// <param name="pixelBuffer">The encoder-owned buffer.</param>
    internal void CopyRecordingFrame(PixelBufferState pixelBuffer)
    {
        ArgumentNullException.ThrowIfNull(pixelBuffer);
        using var pool = new Pool();
        using SKImage presentation = SnapshotPresentation();
        ServiceLookup.Get<IMetalWindow>().DrawToSharedSurface(Gpu, ServiceLookup.Get<IPixelBuffer>().Surface(pixelBuffer), RecordingWidth, RecordingHeight, target => DrawAspectFit(target, presentation, RecordingWidth, RecordingHeight));
    }

    /// <summary>Maps a Cocoa mouse event in this window to the page's logical coordinates and forwards it to the browser.</summary>
    /// <param name="evt">The Cocoa input event.</param>
    /// <param name="browser">The browser receiving page input.</param>
    internal void HandleEvent(nint evt, IPlatformBrowser browser)
    {
        ArgumentNullException.ThrowIfNull(browser);
        IMetalWindow gpu = ServiceLookup.Get<IMetalWindow>();
        int type = gpu.EventType(evt);
        if (!gpu.OwnsEvent(Gpu, evt) || !TryPageLocation(evt, out SKPointI location))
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

    private static InvalidOperationException NotOpen() => new("The macOS window is not open.");

    private static void DrawAspectFit(SKCanvas canvas, SKImage image, int width, int height)
    {
        canvas.Clear(OrbScene.Ground);
        canvas.DrawImage(image, OrbScene.AspectFit(image.Width, image.Height, width, height), SKSamplingOptions.Default);
    }

    private bool TryPageLocation(nint evt, out SKPointI location)
    {
        // Cocoa's origin is the bottom left; its event locations are in points.
        IMetalWindow gpu = ServiceLookup.Get<IMetalWindow>();
        WindowPoint point = gpu.EventLocation(evt);
        WindowGeometry bounds = gpu.Geometry(Gpu);
        return OrbScene.TryToScene(point.X, bounds.Height - point.Y, bounds.Width, bounds.Height, PointSize, out location);
    }

    /// <summary>Draws the orb in its slot, the page over the scene and a shown popup, mapped onto the canvas's pixel size.</summary>
    private void Compose(SKCanvas canvas, double seconds, in SceneLayout layout)
    {
        canvas.Clear(OrbScene.Ground);
        canvas.Save();
        layout.MapScene(canvas);
        layout.DrawOrb(canvas, seconds);
        DrawPicture(canvas, _page, layout.PageSource, layout.SceneBounds);
        DrawPicture(canvas, _popup, layout.PopupSource, layout.PopupDestination);

        canvas.Restore();
    }

    private SKImage SnapshotPresentation() =>
        (_presentation ?? throw new IOException("No completed window frame is available for recording.")).Snapshot();

    /// <summary>Returns the presentation surface at the given size, replacing it when the size changed.</summary>
    private SKSurface PresentationSurface(SKSizeI size)
    {
        if (_presentation is { } current && _presentationSize == size)
        {
            return current;
        }

        _presentation?.Dispose();
        _presentation = null;
        _presentation = ServiceLookup.Get<IMetalWindow>().CreateSurface(Gpu, size.Width, size.Height);
        _presentationSize = size;
        return _presentation;
    }

    /// <summary>
    /// Returns a layer's picture at the frame's size on the main thread, which the core gave it: a picture of another size
    /// is freed and made again, as no other thread uses it.
    /// </summary>
    private MetalPicture Picture(MetalPicture?[] pictures, int picture, int width, int height)
    {
        if (pictures[picture] is { } current && current.Width == width && current.Height == height)
        {
            return current;
        }

        IMetalWindow gpu = ServiceLookup.Get<IMetalWindow>();
        MetalPicture made = gpu.CreatePicture(Gpu, width, height);
        if (pictures[picture] is { } replaced)
        {
            gpu.ReleasePicture(replaced);
        }

        pictures[picture] = made;
        return made;
    }

    /// <summary>Draws a layer's picture on screen through the draw context, when the layout shows one.</summary>
    private void DrawPicture(SKCanvas canvas, MetalPicture?[] pictures, PictureSource? source, SKRect destination)
    {
        if (source is not { } shown || pictures[shown.Picture] is not { } picture)
        {
            return;
        }

        using SKImage image = ServiceLookup.Get<IMetalWindow>().WrapPicture(Gpu, picture);
        canvas.DrawImage(image, shown.Visible, destination, SKSamplingOptions.Default);
    }

    /// <summary>Releases the pictures, surfaces, import side and signal, after the GPU has finished with them.</summary>
    private void ReleaseGpuObjects(IMetalWindow gpu)
    {
        foreach (MetalPicture?[] pictures in (MetalPicture?[][])[_page, _popup])
        {
            for (int picture = 0; picture < pictures.Length; picture++)
            {
                if (pictures[picture] is { } released)
                {
                    gpu.ReleasePicture(released);
                    pictures[picture] = null;
                }
            }
        }

        _presentation?.Dispose();
        _presentation = null;
        _recording?.Dispose();
        _recording = null;
        if (_import is { } import)
        {
            gpu.CloseImport(import);
            _import = null;
        }

        if (_signal is { } signal)
        {
            gpu.ReleaseSignal(signal);
            _signal = null;
        }
    }

    /// <summary>One loop iteration's autorelease pool.</summary>
    private sealed class Pool : IDisposable
    {
        private readonly nint _pool = ServiceLookup.Get<IAppKitApplication>().CreatePool();

        public void Dispose() => ServiceLookup.Get<IAppKitApplication>().ReleasePool(_pool);
    }
}
