// Copyright (c) Denice.ai. All rights reserved.

using System.Diagnostics.CodeAnalysis;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.Windows.Native;
using Denice.Desktop.Browser;
using Denice.Desktop.Frames;
using SkiaSharp;

namespace Denice.CrossPlatform.Windows.Desktop;

/// <summary>
/// Owns a Win32 desktop window (<see cref="IWin32Window"/>, the owner of user32 and shcore) and takes its decoded events
/// on the calling thread: the close request, the Reduce Motion signal, and pointer input mapped to the scene for the
/// registered browser, which the desktop lifetime owns.
/// </summary>
[SuppressMessage("Design", "CA2216", Justification = "Win32 windows must be destroyed on their owning UI thread.")]
internal sealed class WindowsWindow : IDisposable
{
    private const int StandardDpi = 96;
    private bool _browserAttached;
    private bool _closed;
    private bool _closeRequested;
    private bool _disposed;
    private bool _trackingLeave;

    private WindowsWindow(Handle handle)
    {
        Handle = handle;
    }

    /// <summary>Gets the native window, which GPU presentation creates its surface on.</summary>
    internal Handle Handle { get; }

    /// <summary>Gets a value indicating whether the native window remains open.</summary>
    internal bool IsOpen => !_closed && !_closeRequested && !_disposed;

    /// <summary>Gets a value indicating whether native window cleanup failed.</summary>
    internal bool CleanupFailed { get; private set; }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        if (!ServiceLookup.Get<IWin32Window>().Close(Handle))
        {
            CleanupFailed = true;
        }

        _disposed = true;
    }

    /// <summary>Creates and shows a native desktop window.</summary>
    /// <param name="width">Initial window width.</param>
    /// <param name="height">Initial window height.</param>
    /// <returns>The owner of the created window.</returns>
    internal static WindowsWindow Create(int width, int height) =>
        new(ServiceLookup.Get<IWin32Window>().Open("DENICE — Native GPU Prototype", width, height));

    /// <summary>Converts a physical size to points at a monitor's DPI; an unknown DPI (0) counts as 96.</summary>
    /// <param name="pixels">The physical size.</param>
    /// <param name="dpi">The monitor's DPI.</param>
    /// <returns>The size in points.</returns>
    internal static SKSizeI ToPoints(SKSizeI pixels, int dpi)
    {
        int scale = dpi > 0 ? dpi : StandardDpi;
        return new SKSizeI((int)Math.Round(pixels.Width * (double)StandardDpi / scale), (int)Math.Round(pixels.Height * (double)StandardDpi / scale));
    }

    /// <summary>Starts sending native pointer messages to the registered browser, which the desktop lifetime owns.</summary>
    internal void AttachBrowser() => _browserAttached = true;

    /// <summary>Reads the current drawable client dimensions.</summary>
    /// <returns>The client width and height.</returns>
    internal SKSizeI GetClientSize()
    {
        WindowGeometry geometry = ServiceLookup.Get<IWin32Window>().Geometry(Handle);
        return new SKSizeI(geometry.Width, geometry.Height);
    }

    /// <summary>
    /// Gets the client area in points (device-independent, 96 per inch): the physical client size divided by the scale of
    /// the monitor the window is on.
    /// </summary>
    /// <returns>The client size in points.</returns>
    internal SKSizeI GetClientPoints()
    {
        WindowGeometry geometry = ServiceLookup.Get<IWin32Window>().Geometry(Handle);
        return ToPoints(new SKSizeI(geometry.Width, geometry.Height), geometry.Dpi);
    }

    /// <summary>Shows a title, such as the recording's failure, in the window title bar.</summary>
    /// <param name="title">The title to display.</param>
    internal void ShowTitle(string title) => _ = ServiceLookup.Get<IWin32Window>().SetTitle(Handle, title);

    /// <summary>
    /// Takes the window's pending events without blocking the browser pump; their pointer input maps to the scene as the
    /// fit says.
    /// </summary>
    /// <param name="fit">How the scene sits in the window.</param>
    /// <exception cref="InvalidOperationException">The window's own handling of a message failed; the message says what.</exception>
    internal void Pump(SceneFit fit)
    {
        IWin32Window win32 = ServiceLookup.Get<IWin32Window>();
        while (win32.NextEvent(Handle) is { } next)
        {
            switch (next.Kind)
            {
                case WindowEventKind.Quit:
                    // WM_QUIT requests the ordered close; the pump stops at it.
                    _closeRequested = true;
                    return;
                case WindowEventKind.CloseRequested:
                    _closeRequested = true;
                    break;
                case WindowEventKind.Closed:
                    _closed = true;
                    break;
                case WindowEventKind.ReduceMotionChanged:
                    ServiceLookup.Get<WindowsReduceMotion>().Changed();
                    break;
                case WindowEventKind.Failed:
                    throw new InvalidOperationException(next.Failure);
                default:
                    Pointer(win32, next, fit);
                    break;
            }
        }
    }

    private void Pointer(IWin32Window win32, WindowEvent value, SceneFit fit)
    {
        if (!_browserAttached)
        {
            return;
        }

        IPlatformBrowser browser = ServiceLookup.Get<IPlatformBrowser>();
        if (value.Kind == WindowEventKind.PointerLeft)
        {
            _trackingLeave = false;
            browser.MouseMove(-1, -1, true);
            return;
        }

        WindowGeometry geometry = win32.Geometry(Handle);
        SKSizeI points = ToPoints(new SKSizeI(geometry.Width, geometry.Height), geometry.Dpi);
        if (!fit.TryToScene(value.X, value.Y, geometry.Width, geometry.Height, points, out SKPointI logical) && fit != SceneFit.FollowsWindow)
        {
            // A point in a bar beside a fixed scene maps to nothing.
            return;
        }

        switch (value.Kind)
        {
            case WindowEventKind.PointerMoved:
                if (!_trackingLeave)
                {
                    _trackingLeave = win32.TrackPointerLeave(Handle);
                }

                browser.MouseMove(logical.X, logical.Y, false);
                break;
            case WindowEventKind.Wheel:
                browser.MouseWheel(logical.X, logical.Y, value.WheelX, value.WheelY);
                break;
            case WindowEventKind.PointerPressed or WindowEventKind.PointerReleased:
                bool up = value.Kind == WindowEventKind.PointerReleased;
                if (!up || !value.ButtonsHeld)
                {
                    win32.CapturePointer(Handle, capture: !up);
                }

                int button = value.Button switch { PointerButton.Left => 0, PointerButton.Middle => 1, _ => 2 };
                browser.MouseClick(logical.X, logical.Y, button, up, 1);
                break;
        }
    }
}
