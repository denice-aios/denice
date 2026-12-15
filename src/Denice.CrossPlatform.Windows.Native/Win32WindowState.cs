// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>
/// One desktop window <see cref="Win32Window"/> opened: its HWND, the events its procedure decoded and not yet taken, and
/// whether Windows destroyed it or it was closed. The window's <c>GWLP_USERDATA</c> holds a handle to this state from
/// <c>WM_NCCREATE</c> to <c>WM_NCDESTROY</c>, so its messages reach it whatever other windows the process has. All of it
/// is used on the thread that opened the window and pumps its messages.
/// </summary>
internal sealed class Win32WindowState
{
    /// <summary>Gets or sets the HWND; zero until <c>CreateWindowExW</c> returns.</summary>
    internal nint Window { get; set; }

    /// <summary>Gets the decoded events, oldest first.</summary>
    internal Queue<WindowEvent> Events { get; } = new();

    /// <summary>Gets or sets a value indicating whether Windows destroyed the window (<c>WM_NCDESTROY</c>).</summary>
    internal bool Destroyed { get; set; }

    /// <summary>Gets or sets a value indicating whether the window was closed.</summary>
    internal bool Closed { get; set; }
}
