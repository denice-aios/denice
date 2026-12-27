// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Frames;

namespace Denice.CrossPlatform.Windows.Desktop;

/// <summary>
/// The Windows <see cref="IDisplayThreadPriority"/>: the calling thread runs above normal priority, the level Chromium
/// gives its display-critical threads on Windows, so the frames thread is not held behind them while the machine is busy.
/// Made only in the assembly's Register method.
/// </summary>
internal sealed class WindowsDisplayThreadPriority : IDisplayThreadPriority
{
    /// <summary>
    /// Initializes a new instance of the <see cref="WindowsDisplayThreadPriority"/> class. Made only in the assembly's
    /// Register method.
    /// </summary>
    internal WindowsDisplayThreadPriority()
    {
    }

    /// <inheritdoc />
    public string SetCallingThreadToDisplayLevel()
    {
        Thread.CurrentThread.Priority = ThreadPriority.AboveNormal;
        return "thread priority above normal";
    }
}
