// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>What a <see cref="LinuxWindowEvent"/> reports.</summary>
public enum LinuxWindowEventKind
{
    /// <summary>No event is pending.</summary>
    None,

    /// <summary>The window's size changed (ConfigureNotify).</summary>
    Resized,

    /// <summary>The window manager asked the window to close (WM_DELETE_WINDOW).</summary>
    CloseRequested,

    /// <summary>The server destroyed the window (DestroyNotify).</summary>
    Destroyed,

    /// <summary>The pointer moved (MotionNotify).</summary>
    PointerMoved,

    /// <summary>The pointer left the window (LeaveNotify).</summary>
    PointerLeft,

    /// <summary>A button was pressed (ButtonPress).</summary>
    ButtonPressed,

    /// <summary>A button was released (ButtonRelease).</summary>
    ButtonReleased,
}
