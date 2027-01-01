// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Abstractions.Contracts;
using Denice.Abstractions.Ownership;
using Denice.Composition;

namespace Denice.Desktop.Frames;

/// <summary>
/// One showing on the orb's stack (<see cref="OrbStack"/>): what was asked, the figure it shows, and how it ends. Each
/// change of its state writes one run-output line, <c>orb showing=&lt;id&gt; kind=&lt;logo|flip|text|image&gt;
/// priority=&lt;ambient|normal|alert|boot&gt; state=&lt;queued|forming|formed|releasing|ended&gt; ms=&lt;run ms&gt;</c>,
/// the end's line also with <c>end=&lt;shown|shortened|interrupted|cancelled|refused&gt; held-ms=&lt;ms&gt;</c> and, when
/// it has one, <c>reason="&lt;why&gt;"</c>. It ends once (<see cref="Finish"/>): its caller is told how, on its own thread.
/// Its figure goes with it to whoever holds it, the stack while it waits (<see cref="OrbStack"/>), then the stage that takes
/// it (<see cref="OrbStage"/>), and that holder disposes the figure; the showing itself keeps nothing to release.
/// Thread-safe.
/// </summary>
internal sealed class OrbShowing
{
    private readonly TaskCompletionSource<OrbShowingResult> _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _cancelled;
    private int _finished;

    private OrbShowing(long id, OrbShowRequest request, OrbFigure? figure)
    {
        Id = id;
        Request = request;
        Figure = figure;
    }

    /// <summary>Gets the showing's number, from 1 in the order they were asked for.</summary>
    internal long Id { get; }

    /// <summary>Gets what was asked.</summary>
    internal OrbShowRequest Request { get; }

    /// <summary>Gets the figure it shows; <see langword="null"/> for one refused before it had one.</summary>
    internal OrbFigure? Figure { get; }

    /// <summary>Gets its priority.</summary>
    internal OrbPriority Priority => Request.Priority;

    /// <summary>Gets a value indicating whether its caller has cancelled it.</summary>
    internal bool Cancelled => Volatile.Read(ref _cancelled) != 0;

    /// <summary>Gets how it ended, once it has.</summary>
    internal Task<OrbShowingResult> Ended => _ended.Task;

    /// <summary>Creates a showing of a figure; nothing is written until its first state.</summary>
    /// <param name="id">Its number.</param>
    /// <param name="request">What was asked.</param>
    /// <param name="figure">The figure it shows, or <see langword="null"/> when it is refused before it has one; it leaves its
    /// maker with the showing, for the showing's holder to dispose.</param>
    /// <returns>The showing.</returns>
    internal static OrbShowing Create(long id, OrbShowRequest request, [Owned] OrbFigure? figure)
    {
        if (request == null)
        {
            // No showing will hold it, so it is disposed here.
            figure?.Dispose();
            throw new ArgumentNullException(nameof(request));
        }

        return new OrbShowing(id, request, figure);
    }

    /// <summary>Marks the showing cancelled by its caller; the stack ends it.</summary>
    internal void Cancel() => Volatile.Write(ref _cancelled, 1);

    /// <summary>Writes the showing's line for a state it is now in.</summary>
    /// <param name="state">The state: queued, forming, formed or releasing.</param>
    internal void Note(string state) => Write(state, string.Empty);

    /// <summary>Ends the showing, once: its end's line is written and its caller is told.</summary>
    /// <param name="end">How it ended.</param>
    /// <param name="held">How long it was held fully formed.</param>
    /// <param name="reason">Why it ended so, or <see langword="null"/>.</param>
    /// <returns>The result its caller is told.</returns>
    internal OrbShowingResult Finish(OrbShowingEnd end, TimeSpan held, string? reason)
    {
        var result = new OrbShowingResult(end, held, reason);
        if (Interlocked.Exchange(ref _finished, 1) != 0)
        {
            return result;
        }

        try
        {
            string why = reason is null ? string.Empty : $" reason=\"{reason.Replace('"', '\'')}\"";
            Write("ended", string.Create(CultureInfo.InvariantCulture, $" end={Word(end)} held-ms={(long)held.TotalMilliseconds}{why}"));
        }
        finally
        {
            // Its line is written before its caller is told, and the caller is told even should the line fail.
            _ended.TrySetResult(result);
        }

        return result;
    }

    private static string Word(OrbShowingEnd end) => end switch
    {
        OrbShowingEnd.Shown => "shown",
        OrbShowingEnd.Shortened => "shortened",
        OrbShowingEnd.Interrupted => "interrupted",
        OrbShowingEnd.Cancelled => "cancelled",
        _ => "refused",
    };

    private static string Word(OrbPriority priority) => priority switch
    {
        OrbPriority.Ambient => "ambient",
        OrbPriority.Normal => "normal",
        OrbPriority.Alert => "alert",
        _ => "boot",
    };

    private void Write(string state, string tail) => ServiceLookup.Get<IConsole>().WriteLine(string.Create(
        CultureInfo.InvariantCulture,
        $"orb showing={Id} kind={OrbFigures.Kind(Request.Content)} priority={Word(Request.Priority)} state={state}{tail} ms={ServiceLookup.Get<IRunClock>().Milliseconds}"));
}
