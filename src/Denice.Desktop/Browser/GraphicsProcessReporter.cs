// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.Desktop.Browser;

/// <summary>
/// The reporter of Chromium's graphics (status engineering design S4): when Chromium's graphics process announces itself
/// it reports <c>webengine.graphics</c> Up to the status door (<see cref="IStatus"/>) and waits on that process with the
/// OS's exit signal (<see cref="IProcessExits"/>) on a thread of its own; when the process ends it reports Down. The next
/// graphics process Chromium starts announces itself in turn, which reports Up again. Each reported end is also a
/// <see cref="GraphicsLosses"/> request, on which the browser replaces itself. The end of a process that is no
/// longer the current one, or of the current one once the browser has stopped watching (it is shutting down), is not
/// reported. Thread-safe. One per process, made only in the assembly's Register method.
/// </summary>
internal sealed class GraphicsProcessReporter
{
    private int _current;
    private int _announced;

    /// <summary>
    /// Initializes a new instance of the <see cref="GraphicsProcessReporter"/> class, watching no process. Made only in
    /// the assembly's Register method.
    /// </summary>
    internal GraphicsProcessReporter()
    {
    }

    /// <summary>Gets how many graphics processes have announced themselves (probe).</summary>
    internal int Announcements => Volatile.Read(ref _announced);

    /// <summary>A graphics process announced itself: it is the current one, Up, and watched until it ends.</summary>
    /// <param name="processId">The process's id.</param>
    /// <returns>A task that completes once the process has ended and its end is handled.</returns>
    internal Task Announced(int processId)
    {
        Volatile.Write(ref _current, processId);
        Interlocked.Increment(ref _announced);
        ServiceLookup.Get<IStatus>().Report(IStatus.WebEngineGraphics, PartState.Up, $"gpu process {processId} started");
        return Task.Factory.StartNew(() => Watch(processId), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    /// <summary>Stops watching: the current process's end is no longer reported (the browser is shutting down).</summary>
    internal void Stop() => Volatile.Write(ref _current, 0);

    // The Down reason, as the status design's example gives it: "gpu process 41 exited", with the exit code when the OS
    // provides one ("gpu process 41 exited 139").
    private static string Exited(int processId, uint? exitCode) => exitCode is { } code
        ? string.Create(CultureInfo.InvariantCulture, $"gpu process {processId} exited {code}")
        : string.Create(CultureInfo.InvariantCulture, $"gpu process {processId} exited");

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

        if (Interlocked.CompareExchange(ref _current, 0, processId) == processId)
        {
            ServiceLookup.Get<IStatus>().Report(IStatus.WebEngineGraphics, PartState.Down, Exited(processId, exitCode));
            ServiceLookup.Get<GraphicsLosses>().Ask();
        }
    }
}
