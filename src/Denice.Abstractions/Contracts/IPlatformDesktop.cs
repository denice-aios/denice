// Copyright (c) Denice.ai. All rights reserved.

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
    /// Describes the latest run's frame loop from a moment for a length: its stalls, naming the step each was in, then each
    /// rendered frame's parts, each frame request sent to the browser and each browser frame imported, so a check of a moment
    /// it pressed says whether the host held the page's frames then. The run's latest minute or so of frames is kept.
    /// </summary>
    /// <param name="from">The moment, a timestamp of the run's clock (<see cref="TimeProvider"/> from the lookup).</param>
    /// <param name="length">How long after it to describe.</param>
    /// <returns>The description.</returns>
    string FrameTimeline(long from, TimeSpan length);

    /// <summary>
    /// Runs the desktop on the calling application main thread until its window closes or code ends it, then closes the
    /// browser and finishes the recording. The browser engine is still up: call <see cref="Shutdown"/> once the run's results
    /// are written, also when this throws. The run's inputs (run.record: the optional MP4 destination, which
    /// must not already exist; run.duration: how long after the first application page the run closes and finalizes the
    /// recording) and the desktop's settings (browser, web engine and recording) are read through
    /// <see cref="ISettings"/>, and the run control (<see cref="IRunControl"/>) and clock (<see cref="TimeProvider"/>) got
    /// from the lookup, at each use.
    /// </summary>
    /// <param name="application">The supervised application server; the desktop shows its startup page, then follows its state.</param>
    /// <param name="startup">The start's timeline: the run records its first frame, ready, a fallback and a failure.</param>
    /// <returns>Zero once the run has ended; a failure throws.</returns>
    int Run(IApplicationSession application, IStartupTimeline startup);

    /// <summary>
    /// Ends the latest run after its results are written: shuts the browser engine down, whose own shutdown can end the
    /// process, then stops page speech and releases the mixer, the frames and the window. A browser that did not close keeps
    /// them retained and is not shut down, and the next run is refused. Without a run to end it does nothing.
    /// </summary>
    /// <returns>1 when the window's native release reported an error, otherwise 0.</returns>
    int Shutdown();

    /// <summary>
    /// Gets why <paramref name="service"/> is still retained, or null when it is not: after a run whose browser did not close,
    /// its shutdown released nothing, and Chromium's callbacks may still reach the window, the frames thread and the
    /// browser mixer with its output, so none of them may be disposed while the process lives.
    /// </summary>
    /// <param name="service">A service production is about to dispose at shutdown.</param>
    /// <returns>Why it is kept, or null.</returns>
    string? Retains(object service);
}
