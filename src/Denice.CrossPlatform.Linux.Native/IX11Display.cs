// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>
/// Xlib (<c>libX11</c>): the one owner of libX11 in the native owner table. The desktop opens its display connection,
/// creates and maps its window, reads its events and scopes its startup errors through it. Each call takes the borrowed
/// display connection; window, colormap and atom ids are the X server's.
/// </summary>
internal interface IX11Display
{
    /// <summary>
    /// Opens the default display (<c>XOpenDisplay(NULL)</c>, the <c>DISPLAY</c> environment variable) for use from more than
    /// one thread: <c>XInitThreads</c> first, as Xlib requires before its first call, because the desktop reads the
    /// window's events on its main thread while its frames thread presents through EGL on the same connection.
    /// </summary>
    /// <returns>The display connection, or zero when Xlib cannot lock for threads or no X server answers.</returns>
    nint OpenDefaultDisplay();

    /// <summary>Closes a display connection (<c>XCloseDisplay</c>).</summary>
    /// <param name="display">The display connection.</param>
    /// <returns>The Xlib result.</returns>
    int CloseDisplay(nint display);

    /// <summary>Gets a screen's root window (<c>XRootWindow</c>).</summary>
    /// <param name="display">The display connection.</param>
    /// <param name="screen">The screen.</param>
    /// <returns>The root window.</returns>
    nuint RootWindow(nint display, int screen);

    /// <summary>Finds the one visual with an id (<c>XGetVisualInfo</c> with <c>VisualIDMask</c>, then <c>XFree</c>).</summary>
    /// <param name="display">The display connection.</param>
    /// <param name="visualId">The visual id.</param>
    /// <returns>The visual.</returns>
    /// <exception cref="InvalidOperationException">The server has no such visual, or more than one.</exception>
    X11VisualInfo FindVisual(nint display, int visualId);

    /// <summary>Creates a colormap for a visual (<c>XCreateColormap</c>, <c>AllocNone</c>).</summary>
    /// <param name="display">The display connection.</param>
    /// <param name="window">A window on the visual's screen.</param>
    /// <param name="visual">The visual.</param>
    /// <returns>The colormap.</returns>
    nuint CreateColormap(nint display, nuint window, nint visual);

    /// <summary>Frees a colormap (<c>XFreeColormap</c>).</summary>
    /// <param name="display">The display connection.</param>
    /// <param name="colormap">The colormap.</param>
    /// <returns>The Xlib result.</returns>
    int FreeColormap(nint display, nuint colormap);

    /// <summary>Creates an <c>InputOutput</c> window at the parent's origin with no border (<c>XCreateWindow</c>).</summary>
    /// <param name="display">The display connection.</param>
    /// <param name="parent">The parent window.</param>
    /// <param name="visual">The window's visual and depth.</param>
    /// <param name="width">The width.</param>
    /// <param name="height">The height.</param>
    /// <param name="valueMask">The attributes set in <paramref name="attributes"/>.</param>
    /// <param name="attributes">The window attributes.</param>
    /// <returns>The window, or zero.</returns>
    nuint CreateWindow(nint display, nuint parent, in X11VisualInfo visual, uint width, uint height, nuint valueMask, in X11WindowAttributes attributes);

    /// <summary>Destroys a window (<c>XDestroyWindow</c>).</summary>
    /// <param name="display">The display connection.</param>
    /// <param name="window">The window.</param>
    /// <returns>The Xlib result.</returns>
    int DestroyWindow(nint display, nuint window);

    /// <summary>Maps a window (<c>XMapWindow</c>).</summary>
    /// <param name="display">The display connection.</param>
    /// <param name="window">The window.</param>
    /// <returns>The Xlib result.</returns>
    int MapWindow(nint display, nuint window);

    /// <summary>Sets a window's title (<c>XStoreName</c>).</summary>
    /// <param name="display">The display connection.</param>
    /// <param name="window">The window.</param>
    /// <param name="name">The title.</param>
    /// <returns>The Xlib result.</returns>
    int StoreName(nint display, nuint window, string name);

    /// <summary>Gets the display's default screen number (<c>XDefaultScreen</c>).</summary>
    /// <param name="display">The display connection.</param>
    /// <returns>The screen number.</returns>
    int DefaultScreen(nint display);

    /// <summary>Gets the window that owns a selection, such as a settings manager's (<c>XGetSelectionOwner</c>).</summary>
    /// <param name="display">The display connection.</param>
    /// <param name="selection">The selection's atom.</param>
    /// <returns>The owner, or zero when no window owns the selection.</returns>
    nuint SelectionOwner(nint display, nuint selection);

    /// <summary>Asks the server for a window's events of the masked kinds on this connection (<c>XSelectInput</c>).</summary>
    /// <param name="display">The display connection.</param>
    /// <param name="window">The window, which may be another client's.</param>
    /// <param name="mask">The X event mask.</param>
    /// <returns>The Xlib result.</returns>
    int SelectInput(nint display, nuint window, nint mask);

    /// <summary>Reads a window's 8-bit property whole, of any type (<c>XGetWindowProperty</c>, then <c>XFree</c>).</summary>
    /// <param name="display">The display connection.</param>
    /// <param name="window">The window, which may be another client's.</param>
    /// <param name="property">The property's atom.</param>
    /// <returns>The property's bytes, or <see langword="null"/> when the window has no such 8-bit property.</returns>
    byte[]? ReadProperty(nint display, nuint window, nuint property);

    /// <summary>
    /// Grabs the server for this connection (<c>XGrabServer</c>), so another client's window cannot go away between the
    /// requests that follow; <see cref="UngrabServer"/> ends it.
    /// </summary>
    /// <param name="display">The display connection.</param>
    /// <returns>The Xlib result.</returns>
    int GrabServer(nint display);

    /// <summary>Ends this connection's grab of the server (<c>XUngrabServer</c>).</summary>
    /// <param name="display">The display connection.</param>
    /// <returns>The Xlib result.</returns>
    int UngrabServer(nint display);

    /// <summary>Gets an atom, creating it if it does not exist (<c>XInternAtom</c>).</summary>
    /// <param name="display">The display connection.</param>
    /// <param name="name">The atom name.</param>
    /// <returns>The atom.</returns>
    nuint InternAtom(nint display, string name);

    /// <summary>
    /// Asks the window manager to map a window maximized: its <c>_NET_WM_STATE</c> holds both maximized states
    /// (<c>XChangeProperty</c>).
    /// </summary>
    /// <param name="display">The display connection.</param>
    /// <param name="window">The window, not yet mapped.</param>
    /// <returns>The Xlib result.</returns>
    int SetMaximized(nint display, nuint window);

    /// <summary>Sets a window's one window-manager protocol (<c>XSetWMProtocols</c>).</summary>
    /// <param name="display">The display connection.</param>
    /// <param name="window">The window.</param>
    /// <param name="protocol">The protocol atom.</param>
    /// <returns>Zero when Xlib failed.</returns>
    int SetProtocol(nint display, nuint window, nuint protocol);

    /// <summary>Gets the number of events already received and not yet read (<c>XPending</c>).</summary>
    /// <param name="display">The display connection.</param>
    /// <returns>The number of pending events.</returns>
    int Pending(nint display);

    /// <summary>Reads the next event, waiting for one (<c>XNextEvent</c>).</summary>
    /// <param name="display">The display connection.</param>
    /// <returns>The event.</returns>
    X11Event NextEvent(nint display);

    /// <summary>Flushes the output buffer (<c>XFlush</c>).</summary>
    /// <param name="display">The display connection.</param>
    /// <returns>The Xlib result.</returns>
    int Flush(nint display);

    /// <summary>
    /// Installs the owner's process-wide error handler (<c>XSetErrorHandler</c>): each protocol error reaches
    /// <paramref name="target"/>, and one it leaves alone reaches the handler installed before. One capture at a time.
    /// </summary>
    /// <param name="target">What receives the errors.</param>
    /// <exception cref="InvalidOperationException">A capture is already installed.</exception>
    void BeginErrorCapture(IX11ErrorTarget target);

    /// <summary>Restores the error handler installed before <see cref="BeginErrorCapture"/>.</summary>
    void EndErrorCapture();

    /// <summary>Flushes and waits until the server has processed every request (<c>XSync</c>), keeping queued events.</summary>
    /// <param name="display">The display connection.</param>
    /// <returns>The Xlib result.</returns>
    int Sync(nint display);
}
