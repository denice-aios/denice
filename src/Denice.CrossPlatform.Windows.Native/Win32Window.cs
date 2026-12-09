// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>
/// The owned <see cref="IWin32Window"/> adapter: the single owner of <c>user32</c> and <c>shcore</c> in the native owner
/// table. Its <c>LibraryImport</c> declarations are its own private members. It is made only in this assembly's
/// <see cref="Registration.Register"/> and handed out only as its interface. Each window carries its own procedure target
/// (<see cref="CreateWindow"/>), so a window's messages never follow a later registration or another window's target.
/// </summary>
internal sealed partial class Win32Window : IWin32Window
{
    private const string User32 = "user32";
    private const string Shcore = "shcore";
    private const uint QuitMessage = 0x0012;
    private const uint NonClientCreate = 0x0081;
    private const uint NonClientDestroy = 0x0082;

    // winuser.h: SPI_GETCLIENTAREAANIMATION, the "Animation effects" setting.
    private const uint GetClientAreaAnimation = 0x1042;

    // GWLP_USERDATA: the window's own slot, which holds its target's handle from WM_NCCREATE to WM_NCDESTROY.
    private const int UserData = -21;

    /// <summary>Initializes a new instance of the <see cref="Win32Window"/> class.</summary>
    internal Win32Window()
    {
    }

    /// <inheritdoc />
    public bool ReadClientAreaAnimation() => SystemParametersInfoNative(GetClientAreaAnimation, 0, out int on, 0) != 0
        ? on != 0
        : throw new InvalidOperationException($"SystemParametersInfo could not read the Animation effects setting (error {Marshal.GetLastPInvokeError()}).");

    /// <inheritdoc />
    public int ReadProcessDpiAwareness() => GetProcessDpiAwarenessNative(0, out int awareness) == 0 ? awareness : -1;

    /// <inheritdoc />
    public int WindowDpi(nint window)
    {
        // MONITOR_DEFAULTTONEAREST; MDT_EFFECTIVE_DPI. Windows 8.1+, as the process DPI awareness above.
        nint monitor = MonitorFromWindowNative(window, 2);
        return monitor != 0 && GetDpiForMonitorNative(monitor, 0, out uint x, out _) == 0 ? (int)x : 0;
    }

    /// <inheritdoc />
    public bool SetProcessDpiAwareness(int awareness)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(awareness);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(awareness, 2);
        return SetProcessDpiAwarenessNative(awareness) == 0;
    }

    /// <inheritdoc />
    public unsafe ushort RegisterClass(string className, nint instance)
    {
        ArgumentException.ThrowIfNullOrEmpty(className);
        nint name = Marshal.StringToHGlobalUni(className);
        try
        {
            var definition = new WindowClass
            {
                Size = (uint)Marshal.SizeOf<WindowClass>(),
                Instance = instance,
                ClassName = name,
                Procedure = (nint)(delegate* unmanaged[Stdcall]<nint, uint, nuint, nint, nint>)&WindowProcedure,
            };

            // A registered class is the process's, not its registering owner's: a later owner in the same process (a
            // test layer's freshly registered platform) finds it registered and gets its atom, since a second
            // RegisterClassExW of the name fails. The class's procedure hands each window's messages to that window's own
            // target, so a later registration changes no window's messages.
            var existing = new WindowClass { Size = (uint)Marshal.SizeOf<WindowClass>() };
            ushort registered = ClassInfoNative(instance, name, ref existing);
            return registered != 0 ? registered : RegisterClassNative(in definition);
        }
        finally
        {
            Marshal.FreeHGlobal(name);
        }
    }

    /// <inheritdoc />
    public nint CreateWindow(string className, string title, uint style, int x, int y, int width, int height, nint instance, IWindowProcedureTarget procedure)
    {
        ArgumentException.ThrowIfNullOrEmpty(className);
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(procedure);

        // The creation parameter names the target for this call only; at WM_NCCREATE the window takes its own handle to it.
        GCHandle creating = GCHandle.Alloc(procedure);
        try
        {
            return CreateWindowNative(0, className, title, style, x, y, width, height, 0, 0, instance, GCHandle.ToIntPtr(creating));
        }
        finally
        {
            creating.Free();
        }
    }

    /// <inheritdoc />
    public nint DefaultProcedure(nint window, uint message, nuint wParam, nint lParam) => Default(window, message, wParam, lParam);

    /// <inheritdoc />
    public bool DestroyWindow(nint window)
    {
        ArgumentOutOfRangeException.ThrowIfZero(window);
        return DestroyWindowNative(window) != 0;
    }

    /// <inheritdoc />
    public void ShowWindow(nint window, int command)
    {
        ArgumentOutOfRangeException.ThrowIfZero(window);
        _ = ShowWindowNative(window, command);
    }

    /// <inheritdoc />
    public bool PumpMessage(out WindowMessage message)
    {
        if (PeekMessageNative(out message, 0, 0, 0, 1) == 0)
        {
            return false;
        }

        if (message.Id != QuitMessage)
        {
            _ = TranslateMessageNative(in message);
            _ = DispatchMessageNative(in message);
        }

        return true;
    }

    /// <inheritdoc />
    public bool GetClientRect(nint window, out WindowRectangle rectangle)
    {
        ArgumentOutOfRangeException.ThrowIfZero(window);
        return GetClientRectNative(window, out rectangle) != 0;
    }

    /// <inheritdoc />
    public void CaptureMouse(nint window, bool capture)
    {
        ArgumentOutOfRangeException.ThrowIfZero(window);
        if (capture)
        {
            _ = SetCaptureNative(window);
        }
        else
        {
            _ = ReleaseCaptureNative();
        }
    }

    /// <inheritdoc />
    public bool TrackMouseLeave(nint window)
    {
        ArgumentOutOfRangeException.ThrowIfZero(window);
        var tracking = new MouseTracking { Size = (uint)Marshal.SizeOf<MouseTracking>(), Flags = 2, Window = window };
        return TrackMouseEventNative(ref tracking) != 0;
    }

    /// <inheritdoc />
    public bool ScreenToClient(nint window, ref WindowPoint point)
    {
        ArgumentOutOfRangeException.ThrowIfZero(window);
        return ScreenToClientNative(window, ref point) != 0;
    }

    /// <inheritdoc />
    public bool SetWindowPosition(nint window, WindowRectangle rectangle)
    {
        ArgumentOutOfRangeException.ThrowIfZero(window);
        return SetWindowPosNative(window, 0, rectangle.Left, rectangle.Top, rectangle.Right - rectangle.Left, rectangle.Bottom - rectangle.Top, 0x0014) != 0;
    }

    /// <inheritdoc />
    public WindowRectangle ReadRectangle(nint rectangle)
    {
        ArgumentOutOfRangeException.ThrowIfZero(rectangle);
        return Marshal.PtrToStructure<WindowRectangle>(rectangle);
    }

    /// <inheritdoc />
    public bool SetWindowText(nint window, string text)
    {
        ArgumentOutOfRangeException.ThrowIfZero(window);
        ArgumentNullException.ThrowIfNull(text);
        return SetWindowTextNative(window, text) != 0;
    }

    /// <summary>
    /// One window-procedure call, translated: the target sees the message first, and every message it does not handle goes
    /// to <c>DefWindowProcW</c>. The registered procedure only forwards here, so the tests drive the same path.
    /// </summary>
    /// <param name="procedure">The window's own target; none before its WM_NCCREATE or after its WM_NCDESTROY.</param>
    /// <param name="window">The window.</param>
    /// <param name="message">The message.</param>
    /// <param name="wParam">The message's first parameter.</param>
    /// <param name="lParam">The message's second parameter.</param>
    /// <returns>Zero for a handled message, otherwise <c>DefWindowProcW</c>'s result.</returns>
    internal static nint Dispatch(IWindowProcedureTarget? procedure, nint window, uint message, nuint wParam, nint lParam) =>
        procedure is not null && procedure.Handle(window, message, wParam, lParam)
            ? 0
            : Default(window, message, wParam, lParam);

    private static nint Default(nint window, uint message, nuint wParam, nint lParam)
    {
        ArgumentOutOfRangeException.ThrowIfZero(window);
        return DefaultProcedureNative(window, message, wParam, lParam);
    }

    /// <summary>
    /// The class's procedure: at WM_NCCREATE the window takes its own handle to the target its creation named
    /// (<c>CREATESTRUCTW.lpCreateParams</c>, the first field) into its <c>GWLP_USERDATA</c>; each message goes to that
    /// target; at WM_NCDESTROY, the window's last message, the window's handle is released.
    /// </summary>
    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
    private static nint WindowProcedure(nint window, uint message, nuint wParam, nint lParam)
    {
        if (message == NonClientCreate && Marshal.ReadIntPtr(lParam) is var creating and not 0)
        {
            _ = SetWindowLongNative(window, UserData, GCHandle.ToIntPtr(GCHandle.Alloc(GCHandle.FromIntPtr(creating).Target)));
        }

        nint own = GetWindowLongNative(window, UserData);
        IWindowProcedureTarget? procedure = own == 0 ? null : GCHandle.FromIntPtr(own).Target as IWindowProcedureTarget;
        nint result = Dispatch(procedure, window, message, wParam, lParam);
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
