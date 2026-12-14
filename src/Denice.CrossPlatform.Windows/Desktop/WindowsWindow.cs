// Copyright (c) Denice.ai. All rights reserved.

using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Denice.Composition;
using Denice.CrossPlatform.Failures;
using Denice.CrossPlatform.Windows.Native;
using Denice.Desktop;
using Denice.Desktop.Browser;
using Denice.Desktop.Frames;
using SkiaSharp;

namespace Denice.CrossPlatform.Windows.Desktop;

/// <summary>
/// Owns a Win32 desktop window and dispatches its messages on the calling thread. It reaches user32 and shcore only
/// through their owner, <see cref="IWin32Window"/>, fetched from the lookup where it is used; the registered
/// <see cref="WindowProcedure"/> routes each message of the desktop window class to the window it belongs to.
/// </summary>
[SuppressMessage("Design", "CA2216", Justification = "Win32 windows must be destroyed on their owning UI thread.")]
internal sealed class WindowsWindow : IDisposable
{
    private const int StandardDpi = 96;
    private readonly nint _handle;
    private readonly CallbackFailures _failures;
    private bool _browserAttached;
    private SceneFit _fit;
    private bool _closed;
    private bool _closeRequested;
    private bool _disposed;
    private bool _trackingLeave;

    private WindowsWindow(nint handle, CallbackFailures failures)
    {
        _handle = handle;
        _failures = failures;
    }

    /// <summary>Gets the native window handle used by GPU presentation.</summary>
    internal nint Handle => _handle;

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

        if (!_closed && !ServiceLookup.Get<IWin32Window>().DestroyWindow(_handle))
        {
            CleanupFailed = true;
        }

        ServiceLookup.Get<WindowProcedure>().Remove(_handle);
        _disposed = true;
    }

    /// <summary>Creates and shows a native desktop window.</summary>
    /// <param name="width">Initial window width.</param>
    /// <param name="height">Initial window height.</param>
    /// <param name="failures">The run's graphics recorder, which the window procedure reports its failures through.</param>
    /// <returns>The owner of the created window.</returns>
    internal static WindowsWindow Create(int width, int height, CallbackFailures failures)
    {
        ArgumentNullException.ThrowIfNull(failures);
        IWin32Window win32 = ServiceLookup.Get<IWin32Window>();
        WindowProcedure procedure = ServiceLookup.Get<WindowProcedure>();
        EnsurePhysicalCoordinates(win32);
        nint instance = ServiceLookup.Get<IImagePatcher>().FindModule(null);
        WindowProcedure.EnsureClassRegistered(instance);
        nint handle = win32.CreateWindow(WindowProcedure.ClassName, "DENICE — Native GPU Prototype", 0x00CF0000, 0x100, 0x100, width, height, instance, procedure);
        if (handle == 0)
        {
            throw new InvalidOperationException("Win32 could not create the native desktop window.");
        }

        var window = new WindowsWindow(handle, failures);
        procedure.Add(handle, window);

        // Tim: start "max screen as much as the OS will easily allow": SW_MAXIMIZE.
        win32.ShowWindow(handle, 3);
        return window;
    }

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
        if (!ServiceLookup.Get<IWin32Window>().GetClientRect(_handle, out WindowRectangle rectangle))
        {
            throw new InvalidOperationException("Win32 could not read the desktop client dimensions.");
        }

        return new SKSizeI(rectangle.Right - rectangle.Left, rectangle.Bottom - rectangle.Top);
    }

    /// <summary>
    /// Gets the client area in points (device-independent, 96 per inch): the physical client size divided by the scale of
    /// the monitor the window is on.
    /// </summary>
    /// <returns>The client size in points.</returns>
    internal SKSizeI GetClientPoints() => ToPoints(GetClientSize(), ServiceLookup.Get<IWin32Window>().WindowDpi(_handle));

    /// <summary>Shows a title, such as the recording's failure, in the window title bar.</summary>
    /// <param name="title">The title to display.</param>
    internal void ShowTitle(string title) => _ = ServiceLookup.Get<IWin32Window>().SetWindowText(_handle, title);

    /// <summary>
    /// Dispatches pending native messages without blocking the browser pump; their pointer input maps to the scene as the
    /// fit says, until the next pump.
    /// </summary>
    /// <param name="fit">How the scene sits in the window.</param>
    internal void Pump(SceneFit fit)
    {
        _fit = fit;
        IWin32Window win32 = ServiceLookup.Get<IWin32Window>();
        while (win32.PumpMessage(out WindowMessage message))
        {
            // WM_QUIT is not dispatched: it requests the ordered close.
            if (message.Id == 0x0012)
            {
                _closeRequested = true;
                break;
            }
        }
    }

    /// <summary>
    /// Called from the window class's procedure (<see cref="WindowProcedure"/>, IWin32Window's trampoline): true returns
    /// zero, false defers to DefWindowProcW.
    /// </summary>
    /// <param name="message">The message.</param>
    /// <param name="wParam">The message's first parameter.</param>
    /// <param name="lParam">The message's second parameter.</param>
    /// <returns>Whether the message was handled.</returns>
    internal bool HandleMessage(uint message, nuint wParam, nint lParam)
    {
        try
        {
            if (message == 0x0082)
            {
                _closed = true;
                ServiceLookup.Get<WindowProcedure>().Remove(_handle);
            }
            else if (message == 0x0010)
            {
                _closeRequested = true;
                return true;
            }
            else if (WindowsReduceMotion.IsChange(message, wParam))
            {
                ServiceLookup.Get<WindowsReduceMotion>().Changed();
            }
            else if (message == 0x02E0)
            {
                IWin32Window win32 = ServiceLookup.Get<IWin32Window>();
                if (!win32.SetWindowPosition(_handle, win32.ReadRectangle(lParam)))
                {
                    // Checked, not thrown: recorded for the frame loop, which rethrows it.
                    _ = _failures.Record(Win32CallbackSites.WindowProcedure, new InvalidOperationException("Win32 could not apply the monitor's new DPI rectangle."));
                }
            }
            else
            {
                PointerMessage(message, wParam, lParam);
            }
        }
        catch (Exception error) when (_failures.Record(Win32CallbackSites.WindowProcedure, error))
        {
            // Never unwind a managed exception across the Win32 callback ABI; the frame loop rethrows it.
        }

        return false;
    }

    private static void EnsurePhysicalCoordinates(IWin32Window win32)
    {
        // Windows 8.1+ provides this API. Per-monitor awareness keeps drawable and
        // mouse coordinates physical without requiring a newer Windows 10 API.
        if (win32.ReadProcessDpiAwareness() == 2)
        {
            return;
        }

        // Windows sets a process's awareness once: when another thread's window set it after the read above, this set
        // fails as already set. What decides is the awareness the process ends up with, not whether this call set it.
        _ = win32.SetProcessDpiAwareness(2);
        if (win32.ReadProcessDpiAwareness() != 2)
        {
            throw new InvalidOperationException("DENICE requires per-monitor DPI awareness before native windows are created.");
        }
    }

    private void PointerMessage(uint message, nuint buttons, nint position)
    {
        if (!_browserAttached)
        {
            return;
        }

        IPlatformBrowser browser = ServiceLookup.Get<IPlatformBrowser>();
        if (message == 0x02A3)
        {
            _trackingLeave = false;
            browser.MouseMove(-1, -1, true);
            return;
        }

        if (message is not (0x0200 or 0x0201 or 0x0202 or 0x0204 or 0x0205 or 0x0207 or 0x0208 or 0x020A or 0x020E))
        {
            return;
        }

        var point = new WindowPoint { X = (short)(position.ToInt64() & 0xFFFF), Y = (short)((position.ToInt64() >> 16) & 0xFFFF) };
        IWin32Window win32 = ServiceLookup.Get<IWin32Window>();
        if (message is 0x020A or 0x020E && !win32.ScreenToClient(_handle, ref point))
        {
            throw new InvalidOperationException("Win32 could not translate mouse wheel coordinates.");
        }

        if (!ToScene(point, out SKPointI logical) && _fit != SceneFit.FollowsWindow)
        {
            // A point in a bar beside a fixed scene maps to nothing.
            return;
        }

        if (message == 0x0200)
        {
            TrackPointerLeave(win32);
            browser.MouseMove(logical.X, logical.Y, false);
        }
        else if (message is 0x020A or 0x020E)
        {
            int delta = (short)((buttons >> 16) & 0xFFFF);
            browser.MouseWheel(logical.X, logical.Y, message == 0x020E ? delta : 0, message == 0x020A ? delta : 0);
        }
        else
        {
            bool up = message is 0x0202 or 0x0205 or 0x0208;
            if (up && (buttons & 0x0013) == 0)
            {
                win32.CaptureMouse(_handle, capture: false);
            }
            else if (!up)
            {
                win32.CaptureMouse(_handle, capture: true);
            }

            int button = message switch { 0x0201 or 0x0202 => 0, 0x0207 or 0x0208 => 1, _ => 2 };
            browser.MouseClick(logical.X, logical.Y, button, up, 1);
        }
    }

    private bool ToScene(WindowPoint point, out SKPointI scene)
    {
        SKSizeI size = GetClientSize();
        return _fit.TryToScene(point.X, point.Y, size.Width, size.Height, GetClientPoints(), out scene);
    }

    private void TrackPointerLeave(IWin32Window win32)
    {
        if (!_trackingLeave)
        {
            _trackingLeave = win32.TrackMouseLeave(_handle);
        }
    }
}
