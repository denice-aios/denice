// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Frames;

/// <summary>
/// The frames thread's wait between its checks for a new slot or work (<see cref="FrameThread"/>): until the wake signal
/// is set or the interval has passed, on the calling thread itself. The kernel wakes that thread directly, with no timer
/// thread or thread pool in between: a <c>Task.Delay</c> completes only after the runtime's timer thread and a pool thread
/// have both run, each at the OS's default level, so the frames thread's wake waited on two more threads (on a busy macOS
/// CI runner its 1 ms wait stretched to 256 ms).
/// </summary>
public interface IThreadWait
{
    /// <summary>Waits on the calling thread until <paramref name="wake"/> is set or <paramref name="interval"/> has passed.</summary>
    /// <param name="wake">The signal that ends the wait early, which the caller owns and resets.</param>
    /// <param name="interval">The longest wait.</param>
    void Wait(ManualResetEventSlim wake, TimeSpan interval);
}
