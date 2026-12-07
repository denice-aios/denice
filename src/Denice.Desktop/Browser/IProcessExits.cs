// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Browser;

/// <summary>
/// The OS's own signal that a process has ended, one per OS (status engineering design S4): kqueue's process-exit event
/// on macOS, a process file descriptor (pidfd) on Linux, and the process handle on Windows. It watches a process Denice
/// did not start through .NET, such as Chromium's graphics process, without polling.
/// </summary>
internal interface IProcessExits
{
    /// <summary>Blocks the calling thread until the process has ended; returns at once when it has already ended.</summary>
    /// <param name="processId">The process's id.</param>
    /// <returns>
    /// The process's exit code when the OS provides one: on macOS and Linux only for a process that exited rather than
    /// being ended by a signal (and, on Linux, only before its parent has collected it); on Windows always, once it is
    /// watched. <see langword="null"/> otherwise, and for a process that had already ended.
    /// </returns>
    /// <exception cref="InvalidOperationException">The OS refused to watch the process; the message says why.</exception>
    uint? WaitForExit(int processId);
}
