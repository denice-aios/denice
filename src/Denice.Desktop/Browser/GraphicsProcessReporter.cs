// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.Desktop.Browser;

/// <summary>
/// The watcher of Chromium's graphics process (status engineering design S4): when the process announces itself it
/// becomes the current one, a run-output line notes it (<c>webengine.graphics process=N started ms=...</c>), and it is
/// waited on with the OS's exit signal (<see cref="IProcessExits"/>) on a thread of its own; when it ends,
/// <c>webengine.graphics</c> is reported Down to the status door (<see cref="IStatus"/>): the pictures stopped. A new
/// process starting is not Up: Up is reported only once the page draws again (<see cref="GraphicsStatusWatch"/>). Each
/// reported end is also a <see cref="GraphicsLosses"/> request, on which the browser replaces itself. A new process that
/// announces itself while another is current ends that one the same way, before the OS signals its end. The end of a
/// process that is no longer the current one, or of the current one once the browser has stopped watching (it is shutting
/// down), is not reported. It keeps the moment of each end it reports and gives the current process with the ends before
/// it as one reading, which a crash of the graphics targets and its wait observes (<see cref="GraphicsDiagnostics"/>).
/// Thread-safe. One per process, made only in the assembly's Register method.
/// </summary>
internal sealed class GraphicsProcessReporter
{
    private readonly Lock _gate = new();
    private readonly List<long> _lostAt = [];
    private int _current;
    private int _announced;
    private int _losses;
    private GraphicsDrawing? _drawing;
    private long? _freshAfter;
    private TaskCompletionSource _lost = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>
    /// Initializes a new instance of the <see cref="GraphicsProcessReporter"/> class, watching no process. Made only in
    /// the assembly's Register method.
    /// </summary>
    internal GraphicsProcessReporter()
    {
    }

    /// <summary>Gets how many graphics processes have announced themselves (probe).</summary>
    internal int Announcements => Volatile.Read(ref _announced);

    /// <summary>Gets the current graphics process's id, or 0 while none is running that has announced itself.</summary>
    internal int Current => Volatile.Read(ref _current);

    /// <summary>Gets how many ends of the current graphics process have been reported Down.</summary>
    internal int Losses => Volatile.Read(ref _losses);

    /// <summary>
    /// Gets the current process's drawing as the graphics watch last saw it, frames flowing with a picture from it; null
    /// before it has drawn and from its loss or the stop on. Reads without the lock: safe on the audio thread.
    /// </summary>
    internal GraphicsDrawing? Drawing => Volatile.Read(ref _drawing);

    /// <summary>Gets the moment after which a fresh drawing is wanted (<see cref="WantFresh"/>); null while none is.</summary>
    internal long? FreshWantedAfter
    {
        get
        {
            lock (_gate)
            {
                return _freshAfter;
            }
        }
    }

    /// <summary>
    /// Gets when the latest end of a graphics process was observed, the clock's timestamp, or <see langword="null"/> while
    /// none has ended.
    /// </summary>
    internal long? LastLostAt
    {
        get
        {
            lock (_gate)
            {
                return _lostAt.Count == 0 ? null : _lostAt[^1];
            }
        }
    }

    /// <summary>
    /// The graphics watch saw the page drawn from a process, its frames flowing: the current process's drawing, unless the
    /// process is no longer current. A drawing after the moment a fresh one was wanted answers that want.
    /// </summary>
    /// <param name="process">The process's id.</param>
    /// <param name="at">When, the clock's timestamp.</param>
    internal void Drew(int process, long at)
    {
        lock (_gate)
        {
            if (process == 0 || process != _current)
            {
                return;
            }

            Volatile.Write(ref _drawing, new GraphicsDrawing(new GraphicsTarget(process, _losses), at));
            if (_freshAfter is { } after && at > after)
            {
                _freshAfter = null;
            }
        }
    }

    /// <summary>
    /// Wants the current process seen drawing afresh after a moment, without forcing anything down: the graphics watch asks
    /// the page's frames again while it is Up. Nothing is wanted when the drawing already is from after it.
    /// </summary>
    /// <param name="after">The moment, the clock's timestamp.</param>
    internal void WantFresh(long after)
    {
        lock (_gate)
        {
            if (_drawing is { } drawing && drawing.At > after)
            {
                return;
            }

            _freshAfter = after;
        }
    }

    /// <summary>
    /// Gets the graphics process running now, with the number of ends seen before it, read together: the identity a crash
    /// of Chromium's graphics targets (<see cref="GraphicsDiagnostics"/>).
    /// </summary>
    /// <returns>The process, or <see langword="null"/> while none that announced itself is running.</returns>
    internal GraphicsTarget? Target()
    {
        lock (_gate)
        {
            return _current == 0 ? null : new GraphicsTarget(_current, _losses);
        }
    }

    /// <summary>Gets when an end of a graphics process was observed, by its number.</summary>
    /// <param name="loss">The end's number, counted from 1 (<see cref="Losses"/> after it).</param>
    /// <returns>The clock's timestamp, or <see langword="null"/> while there has not been that end.</returns>
    internal long? LostAt(int loss)
    {
        lock (_gate)
        {
            return loss >= 1 && loss <= _lostAt.Count ? _lostAt[loss - 1] : null;
        }
    }

    /// <summary>Waits until a graphics process has ended after a number of ends: at once when one already has.</summary>
    /// <param name="after">The number of ends already seen (<see cref="Losses"/>).</param>
    /// <param name="stopping">Ends the wait.</param>
    /// <returns>A task that completes once <see cref="Losses"/> is greater than <paramref name="after"/>.</returns>
    internal async Task WhenLostAsync(int after, CancellationToken stopping)
    {
        while (true)
        {
            Task lost;
            lock (_gate)
            {
                if (_losses > after)
                {
                    return;
                }

                lost = _lost.Task;
            }

            await lost.WaitAsync(Timeout.InfiniteTimeSpan, ServiceLookup.Get<TimeProvider>(), stopping).ConfigureAwait(false);
        }
    }

    /// <summary>A graphics process announced itself: it is the current one, noted, and watched until it ends.</summary>
    /// <param name="processId">The process's id.</param>
    /// <returns>A task that completes once the process has ended and its end is handled.</returns>
    internal Task Announced(int processId)
    {
        // Chromium runs one graphics process: a new one announcing itself while another is current means that one is gone,
        // even when the OS has not signalled its end yet (Windows CI run 48199233412: the new process announced itself
        // first, and the page stayed dead with no Down).
        int previous;
        bool lost;
        lock (_gate)
        {
            previous = _current;
            Volatile.Write(ref _current, processId);
            lost = previous != 0 && previous != processId;
            if (lost)
            {
                Ended();
            }
        }

        if (lost)
        {
            Lost(string.Create(CultureInfo.InvariantCulture, $"gpu process {previous} lost; gpu process {processId} started"));
        }

        Interlocked.Increment(ref _announced);
        ServiceLookup.Get<IConsole>().WriteLine(string.Create(CultureInfo.InvariantCulture, $"{IStatus.WebEngineGraphics} process={processId} started ms={ServiceLookup.Get<IRunClock>().Milliseconds}"));
        return Task.Factory.StartNew(() => Watch(processId), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    /// <summary>Stops watching: the current process's end is no longer reported (the browser is shutting down).</summary>
    internal void Stop()
    {
        lock (_gate)
        {
            Volatile.Write(ref _current, 0);
            Volatile.Write(ref _drawing, null);
        }
    }

    // The Down reason, as the status design's example gives it: "gpu process 41 exited", with the exit code when the OS
    // provides one ("gpu process 41 exited 139").
    private static string Exited(int processId, uint? exitCode) => exitCode is { } code
        ? string.Create(CultureInfo.InvariantCulture, $"gpu process {processId} exited {code}")
        : string.Create(CultureInfo.InvariantCulture, $"gpu process {processId} exited");

    // The current process is gone (its end is already counted): Down, with why, and a loss for the browser to replace itself on.
    private static void Lost(string reason)
    {
        ServiceLookup.Get<IStatus>().Report(IStatus.WebEngineGraphics, PartState.Down, reason);
        ServiceLookup.Get<GraphicsLosses>().Ask();
    }

    private void Watch(int processId)
    {
        uint? exitCode;
        try
        {
            exitCode = ServiceLookup.Get<IProcessExits>().WaitForExit(processId);
        }
        catch (InvalidOperationException error)
        {
            ServiceLookup.Get<IConsole>().ErrorWriteLine($"DENICE could not watch Chromium's graphics process {processId}: {error.Message}");
            return;
        }

        bool lost;
        lock (_gate)
        {
            lost = _current == processId;
            if (lost)
            {
                Volatile.Write(ref _current, 0);
                Ended();
            }
        }

        if (lost)
        {
            Lost(Exited(processId, exitCode));
        }
    }

    // Counts the current process's end, then notes when it was observed, and wakes the waits for an end; under the lock.
    // The count goes first: a browser pump that has not seen it yet began before the moment noted, so nothing it observes
    // can pass for drawing after the end.
    private void Ended()
    {
        Volatile.Write(ref _drawing, null);
        Volatile.Write(ref _losses, _losses + 1);
        _lostAt.Add(ServiceLookup.Get<TimeProvider>().GetTimestamp());
        TaskCompletionSource lost = _lost;
        _lost = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = lost.TrySetResult();
    }
}
