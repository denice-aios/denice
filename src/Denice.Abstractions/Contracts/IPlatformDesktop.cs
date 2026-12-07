// Copyright (c) Denice.ai. All rights reserved.

using System.Drawing;

namespace Denice.Abstractions.Contracts;

/// <summary>Owns the native desktop window, graphics composition, and recording lifetime.</summary>
public interface IPlatformDesktop
{
    /// <summary>Gets the most recent recording failure while allowing the desktop to continue.</summary>
    string? LastRecordingError { get; }

    /// <summary>
    /// Gets the first browser audio failure of the latest run, whether or not it recorded; null when audio had no failure.
    /// A failure does not stop the run; it is reported after the desktop closes.
    /// </summary>
    string? LastAudioError { get; }

    /// <summary>Gets the measured rendering and recording timings for the latest run.</summary>
    string LastFrameStatistics { get; }

    /// <summary>
    /// Runs the desktop on the calling application main thread until its window closes or code ends it, then closes the
    /// browser and finishes the recording. The browser engine is still up: call <see cref="Shutdown"/> once the run's results
    /// are written, also when this throws.
    /// </summary>
    /// <param name="application">The supervised application server; the desktop shows its startup page, then follows its state.</param>
    /// <param name="startup">The start's timeline: the run records its first frame, ready, a fallback and a failure.</param>
    /// <param name="recordingPath">The optional MP4 destination, which must not already exist.</param>
    /// <param name="durationSeconds">An optional duration, counted from the first application page, after which to close and finalize recording.</param>
    /// <param name="control">Ends the run from code: on its next tick the run stops as when its window closes, and finalizes the recording.</param>
    /// <param name="clock">The host clock used for frame scheduling and bounded waits.</param>
    /// <param name="browserCachePath">The selected browser profile directory.</param>
    /// <param name="browserDebugPort">The optional localhost debugging port, or zero.</param>
    /// <param name="browserGpuCopyTimeout">How long a borrowed browser GPU copy may stay pending (setting browser.gpuCopyTimeoutSeconds).</param>
    /// <param name="webEngineGpuOwnProcess">Whether the web engine's graphics run as their own process (setting webengine.gpuProcess).</param>
    /// <param name="recordingSize">
    /// The fixed size a recorded run draws and records at off-screen, the window showing it fitted (setting recording.size),
    /// or <see langword="null"/> to follow the window; a run that is not recorded always follows the window.
    /// </param>
    /// <returns>Zero once the run has ended; a failure throws.</returns>
    int Run(IApplicationSession application, IStartupTimeline startup, string? recordingPath, double? durationSeconds, IRunControl control, TimeProvider clock, string browserCachePath, int browserDebugPort, TimeSpan browserGpuCopyTimeout, bool webEngineGpuOwnProcess, Size? recordingSize);

    /// <summary>
    /// Ends the latest run after its results are written: shuts the browser engine down, whose own shutdown can end the
    /// process, then stops page speech and releases the mixer, the frames and the window. A browser that did not close keeps
    /// them retained and is not shut down, and the next run is refused. Without a run to end it does nothing.
    /// </summary>
    /// <returns>1 when the window's native release reported an error, otherwise 0.</returns>
    int Shutdown();
}
