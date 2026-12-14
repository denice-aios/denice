// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>
/// The desktop's X11 window: its display connection, the window on EGL's visual, its title, its events as managed values,
/// and the scope that captures protocol errors while graphics start. Every Xlib call, structure and atom stays in this
/// assembly. The connection is opened for use from more than one thread (the main thread reads events while the frames
/// thread presents through EGL on the same connection); EGL takes the connection and the window as these handles.
/// </summary>
public interface IX11Window
{
    /// <summary>Opens the default display (the DISPLAY variable) for use from more than one thread.</summary>
    /// <returns>The connection, or <see langword="null"/> when Xlib cannot lock for threads or no X server answers.</returns>
    Handle? OpenDisplay();

    /// <summary>Closes a connection <see cref="OpenDisplay"/> opened.</summary>
    /// <param name="display">The connection.</param>
    void CloseDisplay(Handle display);

    /// <summary>
    /// Starts capturing the protocol errors that arrive on a connection: until <see cref="EndErrorCapture"/>, the error is
    /// kept and every error on that connection is withheld from the earlier handler. One capture per process: a second
    /// caller waits until the first ends, and a nested call on the capturing thread throws.
    /// </summary>
    /// <param name="display">The connection.</param>
    /// <exception cref="InvalidOperationException">This thread already has a capture open.</exception>
    void BeginErrorCapture(Handle display);

    /// <summary>Waits until the server has processed every request (keeping queued events), then reports what was captured.</summary>
    /// <returns>The captured protocol error code, or zero when none arrived.</returns>
    int CompleteErrorCapture();

    /// <summary>Restores the earlier error handler and ends the capture; does nothing when none is open.</summary>
    void EndErrorCapture();

    /// <summary>
    /// Creates, names, asks for maximized, maps and flushes an input-output window on the visual EGL chose, listening for
    /// pointer, leave and structure events and for the window manager's close request.
    /// </summary>
    /// <param name="display">The connection.</param>
    /// <param name="visualId">The EGL configuration's native visual id.</param>
    /// <param name="width">The initial width in pixels.</param>
    /// <param name="height">The initial height in pixels.</param>
    /// <param name="title">The initial title.</param>
    /// <returns>The window.</returns>
    /// <exception cref="InvalidOperationException">The visual is missing or not unique, or X11 refused the window or its close protocol.</exception>
    Handle CreateWindow(Handle display, int visualId, int width, int height, string title);

    /// <summary>Sets the window's title and flushes.</summary>
    /// <param name="window">The window.</param>
    /// <param name="title">The title.</param>
    void SetTitle(Handle window, string title);

    /// <summary>
    /// Takes the next pending event that concerns the window, without waiting; events for other windows and kinds the
    /// desktop does not use are skipped.
    /// </summary>
    /// <param name="window">The window.</param>
    /// <returns>The event, or one of kind <see cref="LinuxWindowEventKind.None"/> when nothing is pending.</returns>
    LinuxWindowEvent NextEvent(Handle window);

    /// <summary>Destroys the window, unless the server already did, and frees its colormap. Later calls do nothing.</summary>
    /// <param name="window">The window.</param>
    void DestroyWindow(Handle window);
}
