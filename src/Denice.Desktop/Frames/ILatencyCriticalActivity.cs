// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Frames;

/// <summary>
/// The OS's latency-critical activity for the run's frames, one per OS, declared in the shared desktop core and owned in
/// each OS's implementation library: while the run's frames play, the OS is told the process's timing matters, so it does
/// not stretch the waits of the threads that pace the frames. On macOS an <c>NSProcessInfo</c> activity, latency-critical
/// and user-initiated, which turns off App Nap and timer coalescing for the process; the other OSes have no such state.
/// </summary>
public interface ILatencyCriticalActivity
{
    /// <summary>Begins the activity; does nothing while one is under way.</summary>
    /// <returns>What the OS was told, for the run's output.</returns>
    string Begin();

    /// <summary>Ends the activity, if one is under way.</summary>
    void Finish();
}
