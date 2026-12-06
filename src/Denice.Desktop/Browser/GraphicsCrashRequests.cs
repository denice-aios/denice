// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.Desktop.Browser;

/// <summary>
/// The graphics crashes a diagnostics script asked for (<see cref="IGraphicsCrashTrigger"/>), waiting for the browser's
/// thread: <see cref="CefPlatformBrowser"/> takes each one where it happens, the mid-run crash in its pump and the crash at
/// quit in its close. Thread-safe. One per process, made only in the assembly's Register method.
/// </summary>
internal sealed class GraphicsCrashRequests
{
    private int _now;
    private int _atQuit;

    /// <summary>Asks for a crash; it waits until the browser takes it.</summary>
    /// <param name="moment">When the crash happens.</param>
    /// <exception cref="ArgumentOutOfRangeException">The moment is not one of the crashes.</exception>
    internal void Ask(GraphicsCrashMoment moment)
    {
        switch (moment)
        {
            case GraphicsCrashMoment.Now:
                Volatile.Write(ref _now, 1);
                break;
            case GraphicsCrashMoment.AtQuit:
                Volatile.Write(ref _atQuit, 1);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(moment), moment, "There is no such graphics crash.");
        }
    }

    /// <summary>Takes the mid-run crash's request.</summary>
    /// <returns>Whether it was asked; it is then no longer waiting.</returns>
    internal bool TakeNow() => Interlocked.Exchange(ref _now, 0) == 1;

    /// <summary>Takes the crash at quit's request.</summary>
    /// <returns>Whether it was asked; it is then no longer waiting.</returns>
    internal bool TakeAtQuit() => Interlocked.Exchange(ref _atQuit, 0) == 1;
}
