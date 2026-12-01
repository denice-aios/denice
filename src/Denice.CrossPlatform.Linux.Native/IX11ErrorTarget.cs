// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>
/// What receives Xlib's protocol errors while an error capture is installed (<see cref="IX11Display.BeginErrorCapture"/>).
/// It runs inside Xlib's error handler and must not throw.
/// </summary>
internal interface IX11ErrorTarget
{
    /// <summary>One protocol error.</summary>
    /// <param name="display">The connection the error arrived on.</param>
    /// <param name="errorCode">The XErrorEvent's error code.</param>
    /// <returns><see langword="true"/> when the target took it; otherwise the handler installed before receives it.</returns>
    bool OnError(nint display, byte errorCode);
}
