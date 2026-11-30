// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>
/// What the desktop window class's procedure hands each message to (core-layering design §3: the owner's trampoline only
/// translates the call; the per-OS window logic implements this target with no pointers). The target must not let an
/// exception escape, because the call comes from Win32 across the native ABI.
/// </summary>
internal interface IWindowProcedureTarget
{
    /// <summary>Handles one message.</summary>
    /// <param name="window">The window.</param>
    /// <param name="message">The message.</param>
    /// <param name="wParam">The message's first parameter.</param>
    /// <param name="lParam">The message's second parameter.</param>
    /// <returns><see langword="true"/> when the message is handled and the procedure returns zero;
    /// <see langword="false"/> to pass it to <c>DefWindowProcW</c>.</returns>
    bool Handle(nint window, uint message, nuint wParam, nint lParam);
}
