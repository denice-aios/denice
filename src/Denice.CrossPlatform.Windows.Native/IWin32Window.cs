// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>
/// The desktop's Win32 windows and the OS settings they follow: the one owner of <c>user32</c> and <c>shcore</c> in the
/// native owner table. A window is an opaque <see cref="Handle"/> that only this assembly reads back (this assembly's
/// ANGLE owner creates the window's presentation surface on it). Its messages are decoded here into
/// <see cref="WindowEvent"/>s; the desktop window that holds the handle decides what they mean for the browser.
/// </summary>
public interface IWin32Window
{
    /// <summary>
    /// Reads whether the OS's "Animation effects" setting is on (<c>SystemParametersInfoW</c> with
    /// <c>SPI_GETCLIENTAREAANIMATION</c>): off is Windows' Reduce Motion.
    /// </summary>
    /// <returns><see langword="true"/> when animation effects are on.</returns>
    /// <exception cref="InvalidOperationException">Windows refused the read; the message says why.</exception>
    bool ReadAnimationEffects();

    /// <summary>
    /// Opens a top-level desktop window and shows it maximized. Before the window the process is made per-monitor DPI
    /// aware (client and pointer coordinates are physical pixels), and the desktop window class is registered with the
    /// process module (a registered class is the process's, so a later open finds it registered). The window's messages,
    /// from its creation to its destruction, are decoded into <see cref="WindowEvent"/>s queued for
    /// <see cref="NextEvent"/>, whatever other windows the process has; a close request never destroys the window by
    /// itself, and a monitor's DPI change applies the rectangle Windows suggests.
    /// </summary>
    /// <param name="title">The window title.</param>
    /// <param name="width">The initial width in pixels.</param>
    /// <param name="height">The initial height in pixels.</param>
    /// <returns>The window, closed with <see cref="Close"/>.</returns>
    /// <exception cref="InvalidOperationException">The process could not be made per-monitor DPI aware, the class could
    /// not be registered, or the window could not be created; the message says which.</exception>
    Handle Open(string title, int width, int height);

    /// <summary>Destroys the window, unless Windows already did, and drops its queued events; a second call does nothing.</summary>
    /// <param name="window">The window.</param>
    /// <returns><see langword="false"/> when Windows refused to destroy a window that was still open.</returns>
    bool Close(Handle window);

    /// <summary>
    /// Returns the window's next event. Pending messages of the calling thread are removed and dispatched without waiting
    /// until one yields an event for this window; a quit request (<c>WM_QUIT</c>) is not dispatched and is returned as
    /// <see cref="WindowEventKind.Quit"/>.
    /// </summary>
    /// <param name="window">The window.</param>
    /// <returns>The event, or <see langword="null"/> when the thread's queue is empty.</returns>
    WindowEvent? NextEvent(Handle window);

    /// <summary>Reads the client area's physical size and the effective DPI of the monitor the window is on.</summary>
    /// <param name="window">The window.</param>
    /// <returns>The geometry; its DPI is 0 when the monitor's DPI cannot be read.</returns>
    /// <exception cref="InvalidOperationException">Win32 could not read the client area.</exception>
    WindowGeometry Geometry(Handle window);

    /// <summary>Shows a title in the window's title bar.</summary>
    /// <param name="window">The window.</param>
    /// <param name="title">The title.</param>
    /// <returns>Whether the title was set.</returns>
    bool SetTitle(Handle window, string title);

    /// <summary>Captures the pointer for the window, so a drag that leaves it still reports to it, or releases the capture.</summary>
    /// <param name="window">The window.</param>
    /// <param name="capture"><see langword="true"/> to capture; <see langword="false"/> to release.</param>
    void CapturePointer(Handle window, bool capture);

    /// <summary>Asks for one <see cref="WindowEventKind.PointerLeft"/> event when the pointer next leaves the window.</summary>
    /// <param name="window">The window.</param>
    /// <returns>Whether tracking started.</returns>
    bool TrackPointerLeave(Handle window);
}
