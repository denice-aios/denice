// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Frames;

namespace Denice.CrossPlatform.Linux.Desktop;

/// <summary>
/// The Linux <see cref="IDisplayThreadPriority"/>: the thread keeps its priority. Linux's fair scheduler has no level above
/// a process's own for an ordinary user's thread: raising one means a lower nice value, which is refused without
/// <c>CAP_SYS_NICE</c> or a raised <c>RLIMIT_NICE</c>, and .NET's <c>ThreadPriority</c> does not change a Linux thread's
/// scheduling. Chromium raises its display-critical threads the same way and is refused the same way, so the frames thread
/// does not run below them. Made only in the assembly's Register method.
/// </summary>
internal sealed class LinuxDisplayThreadPriority : IDisplayThreadPriority
{
    /// <summary>
    /// Initializes a new instance of the <see cref="LinuxDisplayThreadPriority"/> class. Made only in the assembly's Register
    /// method.
    /// </summary>
    internal LinuxDisplayThreadPriority()
    {
    }

    /// <inheritdoc />
    public string SetCallingThreadToDisplayLevel() => "priority unchanged: Linux raises a thread only with CAP_SYS_NICE or a raised RLIMIT_NICE";
}
