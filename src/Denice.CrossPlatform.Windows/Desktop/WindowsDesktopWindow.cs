// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.Failures;
using Denice.CrossPlatform.Windows.Browser;
using Denice.CrossPlatform.Windows.Hardware.Desktop;
using Denice.Desktop.Browser;
using Denice.Desktop.Frames;
using SkiaSharp;
using Xilium.CefGlue;

namespace Denice.CrossPlatform.Windows.Desktop;

/// <summary>
/// The Windows desktop window: the Win32 window, and a Direct3D 11 device per thread on the same adapter (frame-ownership
/// design, approved by Tim on 2026-12-05, Decision 2B). The main thread imports on its own device: it opens Chromium's
/// shared texture there, copies it into one of the layer's shareable pictures and waits for that copy only
/// (<see cref="WindowsSharedFrame"/>). The frames thread draws on the compositor's device with ANGLE and Skia
/// (<see cref="WindowsGpuContext"/>), bound to it from <see cref="BeginDrawing"/> to <see cref="EndDrawing"/>: it binds each
/// picture's draw-device texture once (<see cref="DrawnPictures"/>), composes the core's <see cref="SceneLayout"/> into the
/// owned presentation texture at the composition's size, which the encoder reads, copies that fitted into the window
/// surface (1:1 when the scene follows the window), and signals a shared fence with each
/// frame's number after the frame's work, which <see cref="CompletedFrames"/> reads on the import device without waiting.
/// Nothing on the frames thread waits for the GPU per frame. It is registered once per process; the run opens it
/// (<see cref="Open"/>) and closes it (<see cref="Close"/>), after which it may open again.
/// </summary>
internal sealed class WindowsDesktopWindow : IDesktopWindow, IWindowFrames, ILayerPainter
{
    private WindowsWindow? _window;
    private WindowsGpuContext? _context;
    private GpuDeviceState? _import;
    private WindowsSharedFrame? _page;
    private WindowsSharedFrame? _popup;
    private DrawnPictures _pageDrawn = new();
    private DrawnPictures _popupDrawn = new();
    private GpuSharedFenceState? _signalled;
    private GpuSharedFenceState? _observed;
    private bool _drawing;
    private bool _releaseFailed;

    /// <summary>Initializes a new instance of the <see cref="WindowsDesktopWindow"/> class, closed; it opens nothing native.</summary>
    internal WindowsDesktopWindow()
    {
    }

    /// <inheritdoc />
    public bool IsOpen => _window is { IsOpen: true };

    /// <inheritdoc />
    public SKSizeI PixelSize => Window.GetClientSize();

    /// <inheritdoc />
    public SKSizeI PointSize => Window.GetClientPoints();

    /// <inheritdoc />
    public string Renderer => Gpu.DescribeAdapter();

    /// <inheritdoc />
    public bool ReleaseFailed => _releaseFailed;

    /// <inheritdoc />
    /// <remarks>Read from the import device's reference to the shared fence the draw device signals.</remarks>
    public long CompletedFrames => _observed is { } observed ? (long)ServiceLookup.Get<IGpuSharedFence>().CompletedValue(observed) : 0;

    /// <summary>Gets the open compositor: its draw device the encoder shares, and its presentation texture the encoder records.</summary>
    internal WindowsGpuContext Gpu => _context ?? throw NotOpen();

    private WindowsWindow Window => _window ?? throw NotOpen();

    /// <inheritdoc />
    /// <remarks>
    /// Opens the Win32 window on a hardware D3D11 device shared with ANGLE (the draw device), the import device on the same
    /// adapter, both layers' pictures and the shared fence. The draw context is released from the calling thread at the
    /// end, for the frames thread to bind. What was opened is released if a later step fails.
    /// </remarks>
    public void Open(int width, int height, CallbackFailures graphics)
    {
        ArgumentNullException.ThrowIfNull(graphics);
        if (_window is not null)
        {
            throw new InvalidOperationException("The desktop window is already open.");
        }

        _releaseFailed = false;
        _pageDrawn = new DrawnPictures();
        _popupDrawn = new DrawnPictures();
        _window = WindowsWindow.Create(width, height, graphics);
        try
        {
            _context = WindowsGpuContext.Create();
            _context.AttachWindow(_window.Handle);
            GpuDeviceState draw = _context.Device;
            _import = WindowsGpuContext.CreateDeviceOnAdapterOf(draw);
            _page = new WindowsSharedFrame(_import, draw);
            _popup = new WindowsSharedFrame(_import, draw);
            OpenSignal(draw, _import);
            _context.ReleaseCurrent();
        }
        catch
        {
            _ = ReleaseAll();
            throw;
        }
    }

    /// <inheritdoc />
    public void Close()
    {
        if (_window is null)
        {
            return;
        }

        _releaseFailed = ReleaseAll();
    }

    /// <inheritdoc />
    public void Dispose() => Close();

    /// <inheritdoc />
    public IDisposable BeginIteration() => NoIterationScope.Instance;

    /// <inheritdoc />
    public void BeginDrawing()
    {
        Gpu.MakeCurrent();
        _drawing = true;
    }

    /// <inheritdoc />
    /// <remarks>The pictures' bindings are released and the draw context's work waited for before it leaves the thread.</remarks>
    public void EndDrawing()
    {
        if (!_drawing || _context is not { } context)
        {
            return;
        }

        _pageDrawn.Release(context);
        _popupDrawn.Release(context);
        context.FlushAndWait();
        context.ReleaseCurrent();
        _drawing = false;
    }

    /// <inheritdoc />
    /// <remarks>The window sends pointer messages to the registered browser.</remarks>
    public void PumpEvents(SceneFit fit)
    {
        WindowsWindow window = Window;
        window.AttachBrowser();
        window.Pump(fit);
    }

    /// <inheritdoc />
    public SKSurface CreateSurface(int width, int height) => Gpu.CreateSurface(width, height);

    /// <inheritdoc />
    public void ImportBrowserFrame(BrowserLayer layer, int picture, Handle frame, CefColorType format, int width, int height)
    {
        if (frame is null || !frame.TryValue(out D3D11SharedTexture texture))
        {
            throw new BrowserFrameException("CEF supplied an invalid shared texture.");
        }

        if (format is not (CefColorType.Bgra8888 or CefColorType.Rgba8888))
        {
            throw new BrowserFrameException("CEF supplied an unsupported Windows GPU color format.");
        }

        WindowsSharedFrame? shared = layer == BrowserLayer.Popup ? _popup : _page;
        (shared ?? throw NotOpen()).Copy(picture, texture, width, height);
    }

    /// <inheritdoc />
    public void Present(double seconds, in SceneLayout layout, bool toScreen)
    {
        SKSizeI size = layout.PixelSize;
        WindowsGpuContext context = Gpu;
        using (SKSurface target = context.CreatePresentationTarget(size.Width, size.Height))
        {
            layout.Compose(target.Canvas, seconds, this);
            target.Flush();
        }

        // Submitted, not waited for: the recording's conversion and the frame's signal follow on the same device context.
        context.Flush();
        if (!toScreen)
        {
            return;
        }

        context.MakeCurrent();
        context.ResetSkia();
        SKSizeI window = layout.WindowSize;
        using SKSurface screen = context.CreateWindowTarget(window.Width, window.Height);
        screen.Canvas.Clear(SceneDrawing.Ground);
        context.DrawPresentation(screen.Canvas, layout.WindowDestination);
        screen.Flush();
        context.Present();
    }

    /// <inheritdoc />
    public void DrawLayer(SKCanvas canvas, SceneLayer layer, PictureSource source, SKRect destination)
    {
        if (layer == SceneLayer.Popup)
        {
            DrawLayer(canvas, _popup, _popupDrawn, source, destination);
        }
        else
        {
            DrawLayer(canvas, _page, _pageDrawn, source, destination);
        }
    }

    /// <inheritdoc />
    public void SignalFrame(long frame) =>
        ServiceLookup.Get<IGpuSharedFence>().Signal(_signalled ?? throw NotOpen(), checked((ulong)(frame + 1)));

    /// <inheritdoc />
    public void ShowStatus(string message) => Window.ShowTitle(message);

    private static InvalidOperationException NotOpen() => new("The desktop window is not open.");

    /// <summary>Creates the shared fence on the draw device and opens the import device's reference to it through its NT handle.</summary>
    private void OpenSignal(GpuDeviceState draw, GpuDeviceState import)
    {
        IGpuSharedFence fences = ServiceLookup.Get<IGpuSharedFence>();
        _signalled = ServiceLookup.Get<IGpuDevice>().CreateSharedFence(draw);
        nint handle = fences.CreateSharedHandle(_signalled);
        try
        {
            _observed = ServiceLookup.Get<IGpuDevice>().OpenSharedFence(import, handle);
        }
        finally
        {
            fences.CloseSharedHandle(handle);
        }
    }

    /// <summary>Draws a layer's picture through its binding on the draw context, when the layout shows one.</summary>
    private void DrawLayer(SKCanvas canvas, WindowsSharedFrame? frame, DrawnPictures drawn, PictureSource? source, SKRect destination)
    {
        if (source is not { } shown || frame?.Picture(shown.Picture) is not { } picture)
        {
            return;
        }

        WindowsGpuContext context = Gpu;
        context.DrawPicture(drawn.Bind(context, shown.Picture, picture), canvas, shown.Visible, destination);
    }

    /// <summary>
    /// Releases whatever is open, in reverse order of opening: the fence's references, the pictures, the import device, the
    /// draw context and the window.
    /// </summary>
    /// <returns>Whether releasing the context or the window reported an error.</returns>
    private bool ReleaseAll()
    {
        IGpuSharedFence fences = ServiceLookup.Get<IGpuSharedFence>();
        if (_observed is not null)
        {
            fences.Release(_observed);
            _observed = null;
        }

        if (_signalled is not null)
        {
            fences.Release(_signalled);
            _signalled = null;
        }

        _page?.Dispose();
        _page = null;
        _popup?.Dispose();
        _popup = null;
        if (_import is not null)
        {
            ServiceLookup.Get<IGpuDevice>().Release(_import);
            _import = null;
        }

        bool failed = false;
        if (_context is not null)
        {
            _context.Dispose();
            failed = _context.CleanupFailed;
            _context = null;
        }

        if (_window is not null)
        {
            _window.Dispose();
            failed |= _window.CleanupFailed;
            _window = null;
        }

        _drawing = false;
        return failed;
    }
}
