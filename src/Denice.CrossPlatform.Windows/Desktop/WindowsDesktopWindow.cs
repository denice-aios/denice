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
/// texture, which the encoder reads, and copies that to the window surface. It is made by the registered
/// <see cref="DesktopWindowMaker"/>.
/// </summary>
internal sealed class WindowsDesktopWindow : IDesktopWindow
{
    private readonly WindowsWindow _window;
    private readonly WindowsGpuContext _context;
    private readonly WindowsSharedFrame _page;
    private readonly WindowsSharedFrame _popup;
    private bool _disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="WindowsDesktopWindow"/> class: opens the Win32 window on a hardware
    /// D3D11 device shared with ANGLE, with the browser frames' copies on it. What was opened is released if a later step
    /// fails.
    /// </summary>
    /// <param name="width">The initial client width.</param>
    /// <param name="height">The initial client height.</param>
    /// <param name="graphics">Records the window procedure's failures for the run loop.</param>
    /// <param name="copyTimeout">How long a borrowed browser GPU copy may stay pending.</param>
    internal WindowsDesktopWindow(int width, int height, ICallbackFailures graphics, TimeSpan copyTimeout)
    {
        _window = WindowsWindow.Create(width, height, graphics);
        WindowsGpuContext? context = null;
        WindowsSharedFrame? page = null;
        try
        {
            context = WindowsGpuContext.Create();
            context.AttachWindow(_window.Handle);
            page = new WindowsSharedFrame(context.Device, copyTimeout);
            _popup = new WindowsSharedFrame(context.Device, copyTimeout);
            _page = page;
            _context = context;
        }
        catch
        {
            page?.Dispose();
            context?.Dispose();
            _window.Dispose();
            throw;
        }
    }

    /// <inheritdoc />
    public bool IsOpen => _window.IsOpen;

    /// <inheritdoc />
    public SKSizeI PixelSize => _window.GetClientSize();

    /// <inheritdoc />
    public SKSizeI PointSize => _window.GetClientPoints();

    /// <inheritdoc />
    public string Renderer => _context.DescribeAdapter();

    /// <inheritdoc />
    public bool ReleaseFailed => _context.CleanupFailed || _window.CleanupFailed;

    /// <summary>Gets the compositor: its hardware device the encoder shares, and its presentation texture the encoder records.</summary>
    internal WindowsGpuContext Gpu => _context;

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _page.Dispose();
        _popup.Dispose();
        _context.Dispose();
        _window.Dispose();
    }

    /// <inheritdoc />
    public IDisposable BeginIteration() => NoIterationScope.Instance;

    /// <inheritdoc />
    public IDisposable UseGpu()
    {
        _context.MakeCurrent();
        return new GpuScope(_context.ReleaseCurrent);
    }

    /// <inheritdoc />
    /// <remarks>The window sends pointer messages to the registered browser, the one the desktop host hands out.</remarks>
    public void PumpEvents(IPlatformBrowser browser)
    {
        ArgumentNullException.ThrowIfNull(browser);
        _window.AttachBrowser();
        _window.Pump();
    }

    /// <inheritdoc />
    public SKSurface CreateSurface(int width, int height) => _context.CreateSurface(width, height);

    /// <inheritdoc />
    public void ImportBrowserFrame(BrowserLayer layer, scoped in BrowserGpuBuffer buffer, int format, int width, int height)
    {
        if ((CefColorType)format is not (CefColorType.Bgra8888 or CefColorType.Rgba8888))
        {
            throw new BrowserFrameException("CEF supplied an unsupported Windows GPU color format.");
        }

        (layer == BrowserLayer.Popup ? _popup : _page).Copy(in buffer, width, height);
    }

    /// <inheritdoc />
    public void Present(double seconds, in SceneLayout layout)
    {
        SKSizeI size = layout.PixelSize;
        _context.MakeCurrent();
        using (SKSurface target = _context.CreatePresentationTarget(size.Width, size.Height))
        {
            SKCanvas canvas = target.Canvas;
            canvas.Clear(SKColors.Black);
            layout.MapScene(canvas);
            layout.DrawOrb(canvas, seconds);
            if (layout.PageSource is { } page)
            {
                _context.DrawTexture(_page.Texture, canvas, page, layout.SceneBounds);
            }

            if (layout.PopupSource is { } popup)
            {
                _context.DrawTexture(_popup.Texture, canvas, popup, layout.PopupDestination);
            }

            target.Flush();
        }

        _context.FlushAndWait();
        _context.MakeCurrent();
        _context.ResetSkia();
        using SKSurface screen = _context.CreateWindowTarget(size.Width, size.Height);
        _context.DrawTexture(_context.Presentation, screen.Canvas, SKRect.Create(size.Width, size.Height), SKRect.Create(size.Width, size.Height));
        screen.Flush();
        _context.Present();
    }

    /// <inheritdoc />
    public void ShowStatus(string message) => _window.ShowTitle(message);
}
