// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>
/// One desktop window <see cref="X11Window"/> made: its connection, its X window id and colormap, the atoms its close
/// request arrives with, and whether the server destroyed it or it was released.
/// </summary>
/// <param name="display">The borrowed display connection.</param>
/// <param name="window">The X window id.</param>
/// <param name="colormap">The window's colormap.</param>
/// <param name="protocols">The <c>WM_PROTOCOLS</c> atom.</param>
/// <param name="deleteWindow">The <c>WM_DELETE_WINDOW</c> atom.</param>
internal sealed class X11WindowState(nint display, nuint window, nuint colormap, nuint protocols, nuint deleteWindow)
{
    /// <summary>Gets the borrowed display connection.</summary>
    internal nint Display { get; } = display;

    /// <summary>Gets the X window id; this assembly's EGL owner reads it for <c>eglCreateWindowSurface</c>.</summary>
    internal nuint Window { get; } = window;

    /// <summary>Gets the window's colormap.</summary>
    internal nuint Colormap { get; } = colormap;

    /// <summary>Gets the <c>WM_PROTOCOLS</c> atom.</summary>
    internal nuint Protocols { get; } = protocols;

    /// <summary>Gets the <c>WM_DELETE_WINDOW</c> atom.</summary>
    internal nuint DeleteWindow { get; } = deleteWindow;

    /// <summary>Gets or sets a value indicating whether the server destroyed the window (DestroyNotify).</summary>
    internal bool Destroyed { get; set; }

    /// <summary>Gets or sets a value indicating whether the window was released.</summary>
    internal bool Released { get; set; }
}
