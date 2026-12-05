// Copyright (c) Denice.ai. All rights reserved.

using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Denice.Abstractions.Contracts;
using Denice.CrossPlatform.Failures;
using Denice.CrossPlatform.Windows.Native;
using Denice.Desktop;
using Denice.Desktop.Browser;
using Denice.Desktop.Frames;
using SkiaSharp;

namespace Denice.CrossPlatform.Windows.Desktop;

/// <summary>
/// Owns a Win32 desktop window and dispatches its messages on the calling thread. It reaches user32 and shcore only
/// through their owner, <see cref="IWin32Window"/>.
/// </summary>
[SuppressMessage("Design", "CA2216", Justification = "Win32 windows must be destroyed on their owning UI thread.")]
internal sealed class WindowsWindow : IDisposable
{
    private const string ClassName = "DeniceGpuDesktop";
    private const int StandardDpi = 96;
    private static readonly Dictionary<nint, WindowsWindow> Windows = [];
    private static readonly IWin32Window Win32 = Win32Window.Shared;
    private static bool _classRegistered;
    private readonly nint _handle;
    private readonly ICallbackFailures _failures;
    private IPlatformBrowser? _browser;
    private bool _closed;
    private bool _closeRequested;
    private bool _disposed;
    private bool _trackingLeave;

    private WindowsWindow(nint handle, ICallbackFailures failures)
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

        if (!_closed && !Win32.DestroyWindow(_handle))
        {
            CleanupFailed = true;
        }

        Windows.Remove(_handle);
        _disposed = true;
    }

    /// <summary>Creates and shows a native desktop window.</summary>
    /// <param name="width">Initial window width.</param>
    /// <param name="height">Initial window height.</param>
    /// <param name="failures">The run's graphics recorder, which the window procedure reports its failures through.</param>
    /// <returns>The owner of the created window.</returns>
    internal static WindowsWindow Create(int width, int height, ICallbackFailures failures)
    {
        ArgumentNullException.ThrowIfNull(failures);
        EnsurePhysicalCoordinates();
        nint instance = WindowsImagePatcher.Shared.FindModule(null);
        if (!_classRegistered)
        {
            // A registered class is process-owned and reused by subsequent windows.
            if (Win32.RegisterClass(ClassName, instance, Procedure.Instance) == 0)
            {
                throw new InvalidOperationException("Win32 could not register the desktop window class.");
            }

            _classRegistered = true;
        }

        nint handle = Win32.CreateWindow(ClassName, "DENICE — Native GPU Prototype", 0x00CF0000, 0x100, 0x100, width, height, instance);
        if (handle == 0)
        {
            throw new InvalidOperationException("Win32 could not create the native desktop window.");
        }

        var window = new WindowsWindow(handle, failures);
        Windows.Add(handle, window);

        // Tim: start "max screen as much as the OS will easily allow": SW_MAXIMIZE.
        Win32.ShowWindow(handle, 3);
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

    /// <summary>Attaches the browser receiving native pointer messages.</summary>
    /// <param name="browser">The browser owned by the desktop lifetime.</param>
    internal void AttachBrowser(IPlatformBrowser browser) => _browser = browser;

    /// <summary>Reads the current drawable client dimensions.</summary>
    /// <returns>The client width and height.</returns>
    internal SKSizeI GetClientSize()
    {
        if (!Win32.GetClientRect(_handle, out WindowRectangle rectangle))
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
    internal SKSizeI GetClientPoints() => ToPoints(GetClientSize(), Win32.WindowDpi(_handle));

    /// <summary>Shows a title, such as the recording's failure, in the window title bar.</summary>
    /// <param name="title">The title to display.</param>
    internal void ShowTitle(string title) => _ = Win32.SetWindowText(_handle, title);

    /// <summary>Dispatches pending native messages without blocking the browser pump.</summary>
    internal void Pump()
    {
        while (Win32.PumpMessage(out WindowMessage message))
        {
            // WM_QUIT is not dispatched: it requests the ordered close.
            if (message.Id == 0x0012)
            {
                _closeRequested = true;
                break;
            }
        }
    }

    private static void EnsurePhysicalCoordinates()
    {
        // Windows 8.1+ provides this API. Per-monitor awareness keeps drawable and
        // mouse coordinates physical without requiring a newer Windows 10 API.
        if (Win32.ReadProcessDpiAwareness() == 2)
        {
            return;
        }

        if (!Win32.SetProcessDpiAwareness(2) || Win32.ReadProcessDpiAwareness() != 2)
        {
            throw new InvalidOperationException("DENICE requires per-monitor DPI awareness before native windows are created.");
        }
    }

    // Called from the window class's procedure (IWin32Window's trampoline): true returns zero, false defers to
    // DefWindowProcW.
    private bool HandleMessage(uint message, nuint wParam, nint lParam)
    {
        try
        {
            if (message == 0x0082)
            {
                _closed = true;
                Windows.Remove(_handle);
            }
            else if (message == 0x0010)
            {
                _closeRequested = true;
                return true;
            }
            else if (message == 0x02E0)
            {
                if (!Win32.SetWindowPosition(_handle, Win32.ReadRectangle(lParam)))
                {
                    // Checked, not thrown: recorded for the frame loop, which rethrows it.
                    _ = _failures.Record(CallbackSites.WindowProcedure, new InvalidOperationException("Win32 could not apply the monitor's new DPI rectangle."));
                }
            }
            else
            {
                PointerMessage(message, wParam, lParam);
            }
        }
        catch (Exception error) when (_failures.Record(CallbackSites.WindowProcedure, error))
        {
            // Never unwind a managed exception across the Win32 callback ABI; the frame loop rethrows it.
        }

        return false;
    }

    private void PointerMessage(uint message, nuint buttons, nint position)
    {
        if (_browser is null)
        {
            return;
        }

        if (message == 0x02A3)
        {
            _trackingLeave = false;
            _browser.MouseMove(-1, -1, true);
            return;
        }

        if (message is not (0x0200 or 0x0201 or 0x0202 or 0x0204 or 0x0205 or 0x0207 or 0x0208 or 0x020A or 0x020E))
        {
            return;
        }

        var point = new WindowPoint { X = (short)(position.ToInt64() & 0xFFFF), Y = (short)((position.ToInt64() >> 16) & 0xFFFF) };
        if (message is 0x020A or 0x020E && !Win32.ScreenToClient(_handle, ref point))
        {
            throw new InvalidOperationException("Win32 could not translate mouse wheel coordinates.");
        }

        SKPointI logical = ToScene(point);
        if (message == 0x0200)
        {
            TrackPointerLeave();
            _browser.MouseMove(logical.X, logical.Y, false);
        }
        else if (message is 0x020A or 0x020E)
        {
            int delta = (short)((buttons >> 16) & 0xFFFF);
            _browser.MouseWheel(logical.X, logical.Y, message == 0x020E ? delta : 0, message == 0x020A ? delta : 0);
        }
        else
        {
            bool up = message is 0x0202 or 0x0205 or 0x0208;
            if (up && (buttons & 0x0013) == 0)
            {
                Win32.CaptureMouse(_handle, capture: false);
            }
            else if (!up)
            {
                Win32.CaptureMouse(_handle, capture: true);
            }

            int button = message switch { 0x0201 or 0x0202 => 0, 0x0207 or 0x0208 => 1, _ => 2 };
            _browser.MouseClick(logical.X, logical.Y, button, up, 1);
        }
    }

    private SKPointI ToScene(WindowPoint point)
    {
        SKSizeI size = GetClientSize();
        _ = OrbScene.TryToScene(point.X, point.Y, size.Width, size.Height, GetClientPoints(), out SKPointI scene);
        return scene;
    }

    private void TrackPointerLeave()
    {
        if (!_trackingLeave)
        {
            _trackingLeave = Win32.TrackMouseLeave(_handle);
        }
    }

    /// <summary>The desktop window class's procedure target: each message goes to the window it belongs to.</summary>
    private sealed class Procedure : IWindowProcedureTarget
    {
        private Procedure()
        {
        }

        internal static Procedure Instance { get; } = new();

        public bool Handle(nint window, uint message, nuint wParam, nint lParam) =>
            Windows.TryGetValue(window, out WindowsWindow? owner) && owner.HandleMessage(message, wParam, lParam);
    }
}
