// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Failures;
using Denice.CrossPlatform.Windows.Hardware.Desktop;
using Denice.Desktop.Browser;
using Denice.Desktop.Frames;
using SkiaSharp;
using Xilium.CefGlue;

namespace Denice.CrossPlatform.Windows.Desktop;

/// <summary>
/// The Windows desktop window: the Win32 window, the hardware D3D11 and ANGLE compositor, and the two owned copies of
/// Chromium's shared textures (page and popup). It draws the core's <see cref="SceneLayout"/> into the owned presentation
/// texture at the composition's size, which the encoder reads, and copies that fitted into the window surface (1:1 when the
/// scene follows the window). It is registered once per process; the run
/// opens it (<see cref="Open"/>) and closes it (<see cref="Close"/>), after which it may open again. All of it runs on the
/// desktop's main thread, except <see cref="Present"/> on the frames thread inside <see cref="UseGpu"/>.
/// </summary>
internal sealed class WindowsDesktopWindow : IDesktopWindow
{
    private WindowsWindow? _window;
    private WindowsGpuContext? _context;
    private WindowsSharedFrame? _page;
    private WindowsSharedFrame? _popup;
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

    /// <summary>Gets the open compositor: its hardware device the encoder shares, and its presentation texture the encoder records.</summary>
    internal WindowsGpuContext Gpu => _context ?? throw new InvalidOperationException("The desktop window is not open.");

    private WindowsWindow Window => _window ?? throw new InvalidOperationException("The desktop window is not open.");

    /// <inheritdoc />
    /// <remarks>
    /// Opens the Win32 window on a hardware D3D11 device shared with ANGLE, with the browser frames' copies on it. What was
    /// opened is released if a later step fails.
    /// </remarks>
    public void Open(int width, int height, CallbackFailures graphics, TimeSpan browserGpuCopyTimeout)
    {
        ArgumentNullException.ThrowIfNull(graphics);
        if (_window is not null)
        {
            throw new InvalidOperationException("The desktop window is already open.");
        }

        _releaseFailed = false;
        WindowsWindow window = WindowsWindow.Create(width, height, graphics);
        WindowsGpuContext? context = null;
        WindowsSharedFrame? page = null;
        try
        {
            context = WindowsGpuContext.Create();
            context.AttachWindow(window.Handle);
            page = new WindowsSharedFrame(context.Device, browserGpuCopyTimeout);
            _popup = new WindowsSharedFrame(context.Device, browserGpuCopyTimeout);
        }
        catch
        {
            page?.Dispose();
            context?.Dispose();
            window.Dispose();
            throw;
        }

        _page = page;
        _context = context;
        _window = window;
    }

    /// <inheritdoc />
    public void Close()
    {
        if (_window is null)
        {
            return;
        }

        _page?.Dispose();
        _popup?.Dispose();
        _context?.Dispose();
        _window.Dispose();
        _releaseFailed = (_context?.CleanupFailed ?? false) || _window.CleanupFailed;
        _page = null;
        _popup = null;
        _context = null;
        _window = null;
    }

    /// <inheritdoc />
    public void Dispose() => Close();

    /// <inheritdoc />
    public IDisposable BeginIteration() => NoIterationScope.Instance;

    /// <inheritdoc />
    public IDisposable UseGpu()
    {
        WindowsGpuContext context = Gpu;
        context.MakeCurrent();
        return new GpuScope(context.ReleaseCurrent);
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
    public void ImportBrowserFrame(BrowserLayer layer, scoped in BrowserGpuBuffer buffer, int format, int width, int height)
    {
        if ((CefColorType)format is not (CefColorType.Bgra8888 or CefColorType.Rgba8888))
        {
            throw new BrowserFrameException("CEF supplied an unsupported Windows GPU color format.");
        }

        WindowsSharedFrame? frame = layer == BrowserLayer.Popup ? _popup : _page;
        (frame ?? throw new InvalidOperationException("The desktop window is not open.")).Copy(in buffer, width, height);
    }

    /// <inheritdoc />
    public void Present(double seconds, in SceneLayout layout)
    {
        SKSizeI size = layout.PixelSize;
        WindowsGpuContext context = Gpu;
        context.MakeCurrent();
        using (SKSurface target = context.CreatePresentationTarget(size.Width, size.Height))
        {
            SKCanvas canvas = target.Canvas;
            canvas.Clear(OrbScene.Ground);
            layout.MapScene(canvas);
            layout.DrawOrb(canvas, seconds);
            if (layout.PageSource is { } page && _page is { } pageFrame)
            {
                context.DrawTexture(pageFrame.Texture, canvas, page, layout.SceneBounds);
            }

            if (layout.PopupSource is { } popup && _popup is { } popupFrame)
            {
                context.DrawTexture(popupFrame.Texture, canvas, popup, layout.PopupDestination);
            }

            target.Flush();
        }

        context.FlushAndWait();
        context.MakeCurrent();
        context.ResetSkia();
        SKSizeI window = layout.WindowSize;
        using SKSurface screen = context.CreateWindowTarget(window.Width, window.Height);
        screen.Canvas.Clear(OrbScene.Ground);
        context.DrawTexture(context.Presentation, screen.Canvas, SKRect.Create(size.Width, size.Height), layout.WindowDestination);
        screen.Flush();
        context.Present();
    }

    /// <inheritdoc />
    public void ShowStatus(string message) => Window.ShowTitle(message);
}
