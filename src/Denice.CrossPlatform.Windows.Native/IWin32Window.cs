// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>
/// The Win32 window, its message loop and the process DPI awareness: the one owner of <c>user32</c> and <c>shcore</c> in
/// the native owner table. Each member is one native step; the desktop window that holds the interface owns every
/// decision (window lifetime, message routing, coordinate mapping, error wording).
/// </summary>
internal interface IWin32Window
{
    /// <summary>
    /// Reads whether the OS's "Animation effects" setting is on (<c>SystemParametersInfoW</c> with
    /// <c>SPI_GETCLIENTAREAANIMATION</c>): off is Windows' Reduce Motion.
    /// </summary>
    /// <returns><see langword="true"/> when animation effects are on.</returns>
    /// <exception cref="InvalidOperationException">Windows refused the read; the message says why.</exception>
    bool ReadClientAreaAnimation();

    /// <summary>Reads the current process's DPI awareness (<c>GetProcessDpiAwareness</c>).</summary>
    /// <returns>The awareness value (0 unaware, 1 system, 2 per monitor), or -1 when it cannot be read.</returns>
    int ReadProcessDpiAwareness();

    /// <summary>Sets the process DPI awareness (<c>SetProcessDpiAwareness</c>).</summary>
    /// <param name="awareness">The awareness value: 0 unaware, 1 system, 2 per monitor.</param>
    /// <returns>Whether the awareness was set.</returns>
    bool SetProcessDpiAwareness(int awareness);

    /// <summary>
    /// Reads the effective DPI of the monitor a window is on (<c>MonitorFromWindow</c>, <c>GetDpiForMonitor</c>), or 0
    /// when it cannot be read.
    /// </summary>
    /// <param name="window">The window.</param>
    /// <returns>The monitor's DPI; 96 is 100% scale.</returns>
    int WindowDpi(nint window);

    /// <summary>
    /// Registers a window class (<c>RegisterClassExW</c>); Win32 copies the class name. A class is the process's: when the
    /// process already registered it, it stays registered and its atom is returned. Its procedure hands each window's
    /// messages to the target that window was created with (<see cref="CreateWindow"/>).
    /// </summary>
    /// <param name="className">The class name.</param>
    /// <param name="instance">The module instance.</param>
    /// <returns>The class atom, or zero when registration failed.</returns>
    ushort RegisterClass(string className, nint instance);

    /// <summary>
    /// Creates a top-level window of a registered class (<c>CreateWindowExW</c>) whose messages, from <c>WM_NCCREATE</c> to
    /// <c>WM_NCDESTROY</c>, go to <paramref name="procedure"/>, whatever other windows or registrations the process has.
    /// </summary>
    /// <param name="className">The class name.</param>
    /// <param name="title">The window title.</param>
    /// <param name="style">The window style.</param>
    /// <param name="x">The left position.</param>
    /// <param name="y">The top position.</param>
    /// <param name="width">The window width.</param>
    /// <param name="height">The window height.</param>
    /// <param name="instance">The module instance.</param>
    /// <param name="procedure">What the class's window procedure hands this window's messages to. The owner's procedure
    /// translates the call and passes every message the target does not handle to <c>DefWindowProcW</c>.</param>
    /// <returns>The window handle, or zero when creation failed.</returns>
    nint CreateWindow(string className, string title, uint style, int x, int y, int width, int height, nint instance, IWindowProcedureTarget procedure);

    /// <summary>Runs the default window procedure (<c>DefWindowProcW</c>).</summary>
    /// <param name="window">The window.</param>
    /// <param name="message">The message identifier.</param>
    /// <param name="wParam">The message's first parameter.</param>
    /// <param name="lParam">The message's second parameter.</param>
    /// <returns>The procedure's result.</returns>
    nint DefaultProcedure(nint window, uint message, nuint wParam, nint lParam);

    /// <summary>Destroys a window (<c>DestroyWindow</c>).</summary>
    /// <param name="window">The window.</param>
    /// <returns>Whether the window was destroyed.</returns>
    bool DestroyWindow(nint window);

    /// <summary>Sets a window's show state (<c>ShowWindow</c>).</summary>
    /// <param name="window">The window.</param>
    /// <param name="command">The show command.</param>
    void ShowWindow(nint window, int command);

    /// <summary>
    /// Removes the calling thread's next pending message without waiting (<c>PeekMessageW</c>, <c>PM_REMOVE</c>) and, unless
    /// it is <c>WM_QUIT</c>, translates and dispatches it to its window procedure (<c>TranslateMessage</c>,
    /// <c>DispatchMessageW</c>).
    /// </summary>
    /// <param name="message">The message removed.</param>
    /// <returns>Whether a message was pending.</returns>
    bool PumpMessage(out WindowMessage message);

    /// <summary>Reads a window's client rectangle (<c>GetClientRect</c>).</summary>
    /// <param name="window">The window.</param>
    /// <param name="rectangle">The client rectangle.</param>
    /// <returns>Whether the rectangle was read.</returns>
    bool GetClientRect(nint window, out WindowRectangle rectangle);

    /// <summary>Captures the mouse for a window (<c>SetCapture</c>) or releases the capture (<c>ReleaseCapture</c>).</summary>
    /// <param name="window">The window.</param>
    /// <param name="capture">Whether to capture; <see langword="false"/> releases.</param>
    void CaptureMouse(nint window, bool capture);

    /// <summary>Asks for the window's next mouse-leave message (<c>TrackMouseEvent</c>, <c>TME_LEAVE</c>).</summary>
    /// <param name="window">The window.</param>
    /// <returns>Whether tracking started.</returns>
    bool TrackMouseLeave(nint window);

    /// <summary>Converts screen coordinates to a window's client coordinates (<c>ScreenToClient</c>).</summary>
    /// <param name="window">The window.</param>
    /// <param name="point">The point, converted in place.</param>
    /// <returns>Whether the point was converted.</returns>
    bool ScreenToClient(nint window, ref WindowPoint point);

    /// <summary>Moves and sizes a window without changing its z-order or activation (<c>SetWindowPos</c>).</summary>
    /// <param name="window">The window.</param>
    /// <param name="rectangle">The new window rectangle.</param>
    /// <returns>Whether the window was moved.</returns>
    bool SetWindowPosition(nint window, WindowRectangle rectangle);

    /// <summary>Reads the rectangle a message's parameter points to, such as <c>WM_DPICHANGED</c>'s suggested rectangle.</summary>
    /// <param name="rectangle">The address of the rectangle, valid for the message.</param>
    /// <returns>The rectangle.</returns>
    WindowRectangle ReadRectangle(nint rectangle);

    /// <summary>Sets a window's title (<c>SetWindowTextW</c>).</summary>
    /// <param name="window">The window.</param>
    /// <param name="text">The title.</param>
    /// <returns>Whether the title was set.</returns>
    bool SetWindowText(nint window, string text);
}
