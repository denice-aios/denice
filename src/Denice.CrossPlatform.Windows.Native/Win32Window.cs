// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.Windows.Native.Hardware;

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>
/// The owned <see cref="IWin32Window"/> adapter: the single owner of <c>user32</c> and <c>shcore</c> in the native owner
/// table. Its <c>LibraryImport</c> declarations are its own private members. It is made only in this assembly's
/// <see cref="Registration.Register"/> and handed out only as its interface. Each window carries its own state
/// (<see cref="Win32WindowState"/>) behind its <c>GWLP_USERDATA</c>, so a window's messages never follow a later
/// registration or another window; the class's procedure decodes each message into that state's event queue.
/// </summary>
internal sealed partial class Win32Window : IWin32Window
{
    /// <summary>The desktop window class's name.</summary>
    internal const string DesktopClassName = "DeniceGpuDesktop";

    private const string User32 = "user32";
    private const string Shcore = "shcore";
    private const uint QuitMessage = 0x0012;
    private const uint CloseMessage = 0x0010;
    private const uint NonClientCreate = 0x0081;
    private const uint NonClientDestroy = 0x0082;
    private const uint SettingChange = 0x001A;
    private const uint DpiChanged = 0x02E0;
    private const uint MouseLeave = 0x02A3;
    private const uint MouseMove = 0x0200;
    private const uint LeftDown = 0x0201;
    private const uint LeftUp = 0x0202;
    private const uint RightDown = 0x0204;
    private const uint RightUp = 0x0205;
    private const uint MiddleDown = 0x0207;
    private const uint MiddleUp = 0x0208;
    private const uint MouseWheel = 0x020A;
    private const uint MouseHorizontalWheel = 0x020E;

    // MK_LBUTTON | MK_RBUTTON | MK_MBUTTON: the buttons a mouse message's first parameter reports held.
    private const nuint HeldButtons = 0x0013;

    // WS_OVERLAPPEDWINDOW at 0x100, 0x100, shown with SW_MAXIMIZE (Tim: start "max screen as much as the OS
    // will easily allow").
    private const uint DesktopStyle = 0x00CF0000;
    private const int DesktopPosition = 0x100;
    private const int Maximize = 3;

    // Process DPI awareness: PROCESS_PER_MONITOR_DPI_AWARE.
    private const int PerMonitorAware = 2;

    // winuser.h: SPI_GETCLIENTAREAANIMATION, the "Animation effects" setting, and SPI_SETCLIENTAREAANIMATION, the setting
    // WM_SETTINGCHANGE names when it changes.
    private const uint GetClientAreaAnimation = 0x1042;
    private const nuint SetClientAreaAnimation = 0x1043;

    // GWLP_USERDATA: the window's own slot, which holds its state's handle from WM_NCCREATE to WM_NCDESTROY.
    private const int UserData = -21;

    /// <summary>Initializes a new instance of the <see cref="Win32Window"/> class.</summary>
    internal Win32Window()
    {
    }

    /// <inheritdoc />
    public bool ReadAnimationEffects() => SystemParametersInfoNative(GetClientAreaAnimation, 0, out int on, 0) != 0
        ? on != 0
        : throw new InvalidOperationException($"SystemParametersInfo could not read the Animation effects setting (error {Marshal.GetLastPInvokeError()}).");

    /// <inheritdoc />
    public Handle Open(string title, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(title);
        RequirePerMonitorAwareness(ReadProcessDpiAwareness, SetProcessDpiAwareness);
        nint instance = ServiceLookup.Get<IImagePatcher>().FindModule(null);
        if (RegisterClass(instance) == 0)
        {
            throw new InvalidOperationException("Win32 could not register the desktop window class.");
        }

        var state = new Win32WindowState();

        // The creation parameter names the state for this call only; at WM_NCCREATE the window takes its own handle to it.
        GCHandle creating = GCHandle.Alloc(state);
        try
        {
            state.Window = CreateWindowNative(0, DesktopClassName, title, DesktopStyle, DesktopPosition, DesktopPosition, width, height, 0, 0, instance, GCHandle.ToIntPtr(creating));
        }
        finally
        {
            creating.Free();
        }

        if (state.Window == 0)
        {
            throw new InvalidOperationException("Win32 could not create the native desktop window.");
        }

        _ = ShowWindowNative(state.Window, Maximize);
        return new Win32WindowReference(state);
    }

    /// <inheritdoc />
    public bool Close(Handle window)
    {
        Win32WindowState state = OwnHandles.State<Win32WindowState>(window);
        if (state.Closed)
        {
            return true;
        }

        state.Closed = true;
        bool destroyed = state.Destroyed || DestroyWindowNative(state.Window) != 0;
        state.Events.Clear();
        return destroyed;
    }

    /// <inheritdoc />
    public WindowEvent? NextEvent(Handle window)
    {
        Win32WindowState state = OwnHandles.State<Win32WindowState>(window);
        if (state.Events.TryDequeue(out WindowEvent queued))
        {
            return queued;
        }

        while (!state.Closed && PeekMessageNative(out WindowMessage message, 0, 0, 0, 1) != 0)
        {
            // WM_QUIT is not dispatched: it requests the ordered close.
            if (message.Id == QuitMessage)
            {
                return new WindowEvent(WindowEventKind.Quit, 0, 0, PointerButton.None, false, 0, 0, null);
            }

            _ = TranslateMessageNative(in message);
            _ = DispatchMessageNative(in message);
            if (state.Events.TryDequeue(out WindowEvent next))
            {
                return next;
            }
        }

        return null;
    }

    /// <inheritdoc />
    public WindowGeometry Geometry(Handle window)
    {
        nint handle = Live(window);
        if (GetClientRectNative(handle, out WindowRectangle client) == 0)
        {
            throw new InvalidOperationException("Win32 could not read the desktop client dimensions.");
        }

        // MONITOR_DEFAULTTONEAREST; MDT_EFFECTIVE_DPI. Windows 8.1+, as the process DPI awareness.
        nint monitor = MonitorFromWindowNative(handle, 2);
        int dpi = monitor != 0 && GetDpiForMonitorNative(monitor, 0, out uint x, out _) == 0 ? (int)x : 0;
        return new WindowGeometry(client.Right - client.Left, client.Bottom - client.Top, dpi);
    }

    /// <inheritdoc />
    public bool SetTitle(Handle window, string title)
    {
        ArgumentNullException.ThrowIfNull(title);
        return SetWindowTextNative(Live(window), title) != 0;
    }

    /// <inheritdoc />
    public void CapturePointer(Handle window, bool capture)
    {
        nint handle = Live(window);
        if (capture)
        {
            _ = SetCaptureNative(handle);
        }
        else
        {
            _ = ReleaseCaptureNative();
        }
    }

    /// <inheritdoc />
    public bool TrackPointerLeave(Handle window)
    {
        var tracking = new MouseTracking { Size = (uint)Marshal.SizeOf<MouseTracking>(), Flags = 2, Window = Live(window) };
        return TrackMouseEventNative(ref tracking) != 0;
    }

    /// <summary>
    /// Makes the process per-monitor DPI aware, or refuses to open a window: Windows 8.1+ provides this API, and per-monitor
    /// awareness keeps drawable and mouse coordinates physical without requiring a newer Windows 10 API.
    /// </summary>
    /// <param name="read">Reads the process's awareness (0 unaware, 1 system, 2 per monitor; -1 unreadable).</param>
    /// <param name="set">Sets the process's awareness; whether Windows set it.</param>
    /// <exception cref="InvalidOperationException">The process is still not per-monitor aware after the set.</exception>
    internal static void RequirePerMonitorAwareness(Func<int> read, Func<int, bool> set)
    {
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(set);
        if (read() == PerMonitorAware)
        {
            return;
        }

        // Windows sets a process's awareness once: when another thread's window set it after the read above, this set
        // fails as already set. What decides is the awareness the process ends up with, not whether this call set it.
        _ = set(PerMonitorAware);
        if (read() != PerMonitorAware)
        {
            throw new InvalidOperationException("DENICE requires per-monitor DPI awareness before native windows are created.");
        }
    }

    /// <summary>Reads the current process's DPI awareness (<c>GetProcessDpiAwareness</c>).</summary>
    /// <returns>The awareness value (0 unaware, 1 system, 2 per monitor), or -1 when it cannot be read.</returns>
    internal static int ReadProcessDpiAwareness() => GetProcessDpiAwarenessNative(0, out int awareness) == 0 ? awareness : -1;

    /// <summary>
    /// One window-procedure call: the message is decoded into the window's state, and every message the window does not
    /// handle itself (all but <c>WM_CLOSE</c>) goes to <c>DefWindowProcW</c>. The registered procedure only forwards here,
    /// so the tests drive the same path.
    /// </summary>
    /// <param name="state">The window's own state; none before its WM_NCCREATE or after its WM_NCDESTROY.</param>
    /// <param name="window">The window.</param>
    /// <param name="message">The message.</param>
    /// <param name="wParam">The message's first parameter.</param>
    /// <param name="lParam">The message's second parameter.</param>
    /// <returns>Zero for a handled message, otherwise <c>DefWindowProcW</c>'s result.</returns>
    internal static nint Dispatch(Win32WindowState? state, nint window, uint message, nuint wParam, nint lParam)
    {
        ArgumentOutOfRangeException.ThrowIfZero(window);
        return state is not null && Decode(state, window, message, wParam, lParam)
            ? 0
            : DefaultProcedureNative(window, message, wParam, lParam);
    }

    // Sets the process DPI awareness (SetProcessDpiAwareness): 0 unaware, 1 system, 2 per monitor.
    private static bool SetProcessDpiAwareness(int awareness)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(awareness);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(awareness, PerMonitorAware);
        return SetProcessDpiAwarenessNative(awareness) == 0;
    }

    // Decodes one message into the window's queue; true when the window handles it itself (WM_CLOSE never destroys).
    private static bool Decode(Win32WindowState state, nint window, uint message, nuint wParam, nint lParam)
    {
        switch (message)
        {
            case NonClientDestroy:
                state.Destroyed = true;
                Queue(state, WindowEventKind.Closed);
                return false;
            case CloseMessage:
                Queue(state, WindowEventKind.CloseRequested);
                return true;
            case SettingChange when wParam == SetClientAreaAnimation:
                Queue(state, WindowEventKind.ReduceMotionChanged);
                return false;
            case DpiChanged:
                WindowRectangle suggested = Marshal.PtrToStructure<WindowRectangle>(lParam);
                if (SetWindowPosNative(window, 0, suggested.Left, suggested.Top, suggested.Right - suggested.Left, suggested.Bottom - suggested.Top, 0x0014) == 0)
                {
                    Fail(state, "Win32 could not apply the monitor's new DPI rectangle.");
                }

                return false;
            case MouseLeave:
                Queue(state, WindowEventKind.PointerLeft);
                return false;
            case MouseMove or LeftDown or LeftUp or RightDown or RightUp or MiddleDown or MiddleUp or MouseWheel or MouseHorizontalWheel:
                Pointer(state, window, message, wParam, lParam);
                return false;
            default:
                return false;
        }
    }

    private static void Pointer(Win32WindowState state, nint window, uint message, nuint wParam, nint lParam)
    {
        var point = new WindowPoint { X = (short)(lParam.ToInt64() & 0xFFFF), Y = (short)((lParam.ToInt64() >> 16) & 0xFFFF) };
        if (message is MouseWheel or MouseHorizontalWheel)
        {
            // A wheel message's point is in screen coordinates.
            if (ScreenToClientNative(window, ref point) == 0)
            {
                Fail(state, "Win32 could not translate mouse wheel coordinates.");
                return;
            }

            int delta = (short)((wParam >> 16) & 0xFFFF);
            state.Events.Enqueue(new WindowEvent(WindowEventKind.Wheel, point.X, point.Y, PointerButton.None, false, message == MouseHorizontalWheel ? delta : 0, message == MouseWheel ? delta : 0, null));
            return;
        }

        bool held = (wParam & HeldButtons) != 0;
        (WindowEventKind kind, PointerButton button) = message switch
        {
            LeftDown => (WindowEventKind.PointerPressed, PointerButton.Left),
            LeftUp => (WindowEventKind.PointerReleased, PointerButton.Left),
            RightDown => (WindowEventKind.PointerPressed, PointerButton.Right),
            RightUp => (WindowEventKind.PointerReleased, PointerButton.Right),
            MiddleDown => (WindowEventKind.PointerPressed, PointerButton.Middle),
            MiddleUp => (WindowEventKind.PointerReleased, PointerButton.Middle),
            _ => (WindowEventKind.PointerMoved, PointerButton.None),
        };
        state.Events.Enqueue(new WindowEvent(kind, point.X, point.Y, button, held, 0, 0, null));
    }

    private static void Queue(Win32WindowState state, WindowEventKind kind) =>
        state.Events.Enqueue(new WindowEvent(kind, 0, 0, PointerButton.None, false, 0, 0, null));

    private static void Fail(Win32WindowState state, string failure) =>
        state.Events.Enqueue(new WindowEvent(WindowEventKind.Failed, 0, 0, PointerButton.None, false, 0, 0, failure));

    // A class is the process's, not its registering owner's: a later owner in the same process (a test layer's freshly
    // registered platform) finds it registered and gets its atom, since a second RegisterClassExW of the name fails. The
    // class's procedure hands each window's messages to that window's own state, so a later registration changes no
    // window's messages.
    private static unsafe ushort RegisterClass(nint instance)
    {
        nint name = Marshal.StringToHGlobalUni(DesktopClassName);
        try
        {
            var definition = new WindowClass
            {
                Size = (uint)Marshal.SizeOf<WindowClass>(),
                Instance = instance,
                ClassName = name,
                Procedure = (nint)(delegate* unmanaged[Stdcall]<nint, uint, nuint, nint, nint>)&WindowProcedure,
            };
            var existing = new WindowClass { Size = (uint)Marshal.SizeOf<WindowClass>() };
            ushort registered = ClassInfoNative(instance, name, ref existing);
            return registered != 0 ? registered : RegisterClassNative(in definition);
        }
        finally
        {
            Marshal.FreeHGlobal(name);
        }
    }

    // The HWND of a window that is still open.
    private static nint Live(Handle window)
    {
        Win32WindowState state = OwnHandles.State<Win32WindowState>(window);
        ObjectDisposedException.ThrowIf(state.Closed, state);
        return state.Window;
    }

    /// <summary>
    /// The class's procedure: at WM_NCCREATE the window takes its own handle to the state its creation named
    /// (<c>CREATESTRUCTW.lpCreateParams</c>, the first field) into its <c>GWLP_USERDATA</c>; each message goes to that
    /// state; at WM_NCDESTROY, the window's last message, the window's handle is released.
    /// </summary>
    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
    private static nint WindowProcedure(nint window, uint message, nuint wParam, nint lParam)
    {
        if (message == NonClientCreate && Marshal.ReadIntPtr(lParam) is var creating and not 0)
        {
            _ = SetWindowLongNative(window, UserData, GCHandle.ToIntPtr(GCHandle.Alloc(GCHandle.FromIntPtr(creating).Target)));
        }

        nint own = GetWindowLongNative(window, UserData);
        Win32WindowState? state = own == 0 ? null : GCHandle.FromIntPtr(own).Target as Win32WindowState;
        nint result = Dispatch(state, window, message, wParam, lParam);
        if (message == NonClientDestroy && own != 0)
        {
            _ = SetWindowLongNative(window, UserData, 0);
            GCHandle.FromIntPtr(own).Free();
        }

        return result;
    }

    [LibraryImport(Shcore, EntryPoint = "SetProcessDpiAwareness")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int SetProcessDpiAwarenessNative(int awareness);

    [LibraryImport(Shcore, EntryPoint = "GetProcessDpiAwareness")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int GetProcessDpiAwarenessNative(nint process, out int awareness);

    [LibraryImport(Shcore, EntryPoint = "GetDpiForMonitor")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int GetDpiForMonitorNative(nint monitor, int type, out uint dpiX, out uint dpiY);

    [LibraryImport(User32, EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int SystemParametersInfoNative(uint action, uint parameter, out int value, uint update);

    [LibraryImport(User32, EntryPoint = "MonitorFromWindow")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint MonitorFromWindowNative(nint window, uint flags);

    [LibraryImport(User32, EntryPoint = "RegisterClassExW")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial ushort RegisterClassNative(in WindowClass value);

    // GetClassInfoExW returns the class's atom when the class is registered (and zero when it is not).
    [LibraryImport(User32, EntryPoint = "GetClassInfoExW")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial ushort ClassInfoNative(nint instance, nint className, ref WindowClass value);

    [LibraryImport(User32, EntryPoint = "CreateWindowExW", StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint CreateWindowNative(uint extendedStyle, string className, string title, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);

    [LibraryImport(User32, EntryPoint = "SetWindowLongPtrW")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint SetWindowLongNative(nint window, int index, nint value);

    [LibraryImport(User32, EntryPoint = "GetWindowLongPtrW")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint GetWindowLongNative(nint window, int index);

    [LibraryImport(User32, EntryPoint = "DefWindowProcW")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint DefaultProcedureNative(nint window, uint message, nuint wParam, nint lParam);

    [LibraryImport(User32, EntryPoint = "DestroyWindow")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int DestroyWindowNative(nint window);

    [LibraryImport(User32, EntryPoint = "ShowWindow")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int ShowWindowNative(nint window, int command);

    [LibraryImport(User32, EntryPoint = "PeekMessageW")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int PeekMessageNative(out WindowMessage message, nint window, uint minimum, uint maximum, uint remove);

    [LibraryImport(User32, EntryPoint = "TranslateMessage")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int TranslateMessageNative(in WindowMessage message);

    [LibraryImport(User32, EntryPoint = "DispatchMessageW")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint DispatchMessageNative(in WindowMessage message);

    [LibraryImport(User32, EntryPoint = "GetClientRect")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int GetClientRectNative(nint window, out WindowRectangle rectangle);

    [LibraryImport(User32, EntryPoint = "SetCapture")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint SetCaptureNative(nint window);

    [LibraryImport(User32, EntryPoint = "ReleaseCapture")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int ReleaseCaptureNative();

    [LibraryImport(User32, EntryPoint = "TrackMouseEvent")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int TrackMouseEventNative(ref MouseTracking tracking);

    [LibraryImport(User32, EntryPoint = "ScreenToClient")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int ScreenToClientNative(nint window, ref WindowPoint point);

    [LibraryImport(User32, EntryPoint = "SetWindowPos")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int SetWindowPosNative(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);

    [LibraryImport(User32, EntryPoint = "SetWindowTextW", StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int SetWindowTextNative(nint window, string text);

    /// <summary>The sequential Win32 WNDCLASSEXW layout.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct WindowClass
    {
        internal uint Size;
        internal uint Style;
        internal nint Procedure;
        internal int ClassExtra;
        internal int WindowExtra;
        internal nint Instance;
        internal nint Icon;
        internal nint Cursor;
        internal nint Background;
        internal nint MenuName;
        internal nint ClassName;
        internal nint SmallIcon;
    }

    /// <summary>The sequential Win32 MSG layout.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct WindowMessage
    {
        internal nint Window;
        internal uint Id;
        internal nuint WParam;
        internal nint LParam;
        internal uint Time;
        internal int X;
        internal int Y;
        internal uint Private;
    }

    /// <summary>The sequential Win32 POINT layout.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct WindowPoint
    {
        internal int X;
        internal int Y;
    }

    /// <summary>The sequential Win32 RECT layout.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct WindowRectangle
    {
        internal int Left;
        internal int Top;
        internal int Right;
        internal int Bottom;
    }

    /// <summary>The sequential Win32 TRACKMOUSEEVENT layout.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct MouseTracking
    {
        internal uint Size;
        internal uint Flags;
        internal nint Window;
        internal uint HoverTime;
    }
}
