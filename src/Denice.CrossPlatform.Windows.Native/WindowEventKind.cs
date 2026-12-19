// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>What a <see cref="WindowEvent"/> reports.</summary>
public enum WindowEventKind
{
    /// <summary>The user or the OS asked the window to close (<c>WM_CLOSE</c>); the window is still open.</summary>
    CloseRequested,

    /// <summary>The window was destroyed (<c>WM_NCDESTROY</c>); it sends nothing more.</summary>
    Closed,

    /// <summary>The thread was asked to quit (<c>WM_QUIT</c>).</summary>
    Quit,

    /// <summary>The OS's "Animation effects" setting changed (<c>WM_SETTINGCHANGE</c> with <c>SPI_SETCLIENTAREAANIMATION</c>).</summary>
    ReduceMotionChanged,

    /// <summary>The pointer moved over the client area (<c>WM_MOUSEMOVE</c>).</summary>
    PointerMoved,

    /// <summary>The pointer left the client area after <see cref="IWin32Window.TrackPointerLeave"/> (<c>WM_MOUSELEAVE</c>).</summary>
    PointerLeft,

    /// <summary>A pointer button went down.</summary>
    PointerPressed,

    /// <summary>A pointer button went up.</summary>
    PointerReleased,

    /// <summary>A wheel turned (<c>WM_MOUSEWHEEL</c>, <c>WM_MOUSEHWHEEL</c>); the point is already in client coordinates.</summary>
    Wheel,

    /// <summary>
    /// The window's own handling of a message failed (applying a monitor's new DPI rectangle, or translating a wheel's
    /// screen point); <see cref="WindowEvent.Failure"/> says what.
    /// </summary>
    Failed,
}
