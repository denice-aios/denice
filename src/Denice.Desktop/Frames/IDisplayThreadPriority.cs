// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Frames;

/// <summary>
/// The OS's scheduling of the frames thread (<see cref="FrameThread"/>), one per OS, declared in the shared desktop core and
/// owned in each OS's implementation library: the thread is raised to the level the OS runs display work at, the level of
/// the desktop's main thread and of Chromium's display-critical threads, so on a busy machine it is not left waiting
/// behind them. A .NET thread starts at the OS's default level: on macOS it is opted out of quality of service at
/// time-sharing priority 31, below the user-interactive 47 of the main thread and of Chromium's compositor, display and
/// graphics threads; on a macOS CI runner with 3 processors its 1 ms wait between frames stretched to 160-256 ms.
/// </summary>
public interface IDisplayThreadPriority
{
    /// <summary>Sets the calling thread to the OS's display level; a refusal leaves it where it was and is described.</summary>
    /// <returns>What the thread runs at now, for the run's output.</returns>
    string SetCallingThreadToDisplayLevel();
}
