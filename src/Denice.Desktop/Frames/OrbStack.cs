// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Abstractions.Ownership;

namespace Denice.Desktop.Frames;

/// <summary>
/// The showings waiting their turn on the orb's display stack (<see cref="IOrbDisplay"/>): highest priority first, first
/// come first served within a priority, taken by the run's frames (<see cref="OrbStage"/>). The boot show is the first
/// showing (<see cref="Boot"/>): the boot logo, set before the window opens, which the frames take first
/// (<see cref="TakeBoot"/>). While a showing asked for is still being made, the stack says so (<see cref="Building"/>), so the
/// boot show can wait for it (<see cref="OrbStage"/>). Cancelling a waiting showing takes it off the stack; a showing on the orb is ended by the
/// frames at their next shared keyframe. The stack owns the figure of every showing on it (<see cref="OrbFigure"/>): taking
/// a showing (<see cref="Take"/>, <see cref="TakeBoot"/>) hands its figure to the taker, the stage that plays it
/// (<see cref="OrbStage"/>); a showing cancelled while it waits has its figure disposed as it leaves, and whatever is still
/// on the stack when it is disposed, at shutdown, is disposed with it. Registered once in the desktop's
/// Registration.Register, so the lookup disposes it at shutdown. Thread-safe.
/// </summary>
internal sealed class OrbStack : IDisposable
{
    private readonly Lock _gate = new();
    private readonly List<OrbShowing> _waiting = [];
    private OrbShowing? _boot;
    private long _asked;
    private int _building;
    private bool _disposed;

    /// <summary>Initializes a new instance of the <see cref="OrbStack"/> class: the one stack, made only in the desktop's Register method.</summary>
    internal OrbStack()
    {
    }

    /// <summary>
    /// Gets a value indicating whether a showing has been asked for and is still being made (its figure built), so it is
    /// not on the stack yet. Read before <see cref="Take"/>: a showing made in between is then on the stack.
    /// </summary>
    internal bool Building => Volatile.Read(ref _building) > 0;

    /// <inheritdoc />
    /// <remarks>
    /// At shutdown, once the run's frames have ended: every showing still waiting, and a boot showing set but never taken,
    /// has its figure disposed; nothing plays them, as before, and nothing is written. A showing put on the stack after this
    /// has its figure disposed at once and ends Cancelled, as a showing cancelled while it waits does, so its caller hears back.
    /// </remarks>
    public void Dispose()
    {
        OrbShowing[] left;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            left = _boot is { } boot ? [boot, .. _waiting] : [.. _waiting];
            _waiting.Clear();
            _boot = null;
        }

        foreach (OrbShowing showing in left)
        {
            showing.Figure?.Dispose();
        }
    }

    /// <summary>Gets the next showing's number, from 1 in the order they were asked for.</summary>
    /// <returns>The number.</returns>
    internal long Ask() => Interlocked.Increment(ref _asked);

    /// <summary>A showing asked for is being made: <see cref="Building"/> until <see cref="Made"/>.</summary>
    internal void Making() => Interlocked.Increment(ref _building);

    /// <summary>A showing that was being made is on the stack, or was refused.</summary>
    internal void Made() => Interlocked.Decrement(ref _building);

    /// <summary>Puts a showing on the stack behind every one of its priority or higher, written queued.</summary>
    /// <param name="showing">The showing.</param>
    /// <param name="cancel">Cancels it: a waiting showing leaves the stack, one on the orb ends at the next shared keyframe.</param>
    internal void Add(OrbShowing showing, CancellationToken cancel)
    {
        ArgumentNullException.ThrowIfNull(showing);
        bool disposed;
        lock (_gate)
        {
            disposed = _disposed;
            if (!disposed)
            {
                int at = _waiting.FindIndex(waiting => waiting.Priority < showing.Priority);
                _waiting.Insert(at < 0 ? _waiting.Count : at, showing);
            }
        }

        if (disposed)
        {
            // Asked once the run has shut down: nothing will play it, so it ends at once.
            Drop(showing, "asked once the orb had shut down");
            return;
        }

        showing.Note("queued");
        if (cancel.CanBeCanceled)
        {
            CancellationTokenRegistration watch = cancel.Register(() => Withdraw(showing));
            _ = showing.Ended.ContinueWith(_ => watch.Dispose(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }

    /// <summary>
    /// Makes the showing of a figure and puts it on the stack (<see cref="Add(OrbShowing, CancellationToken)"/>): the figure
    /// goes with its showing, which the stack owns while it waits.
    /// </summary>
    /// <param name="id">The showing's number (<see cref="Ask"/>).</param>
    /// <param name="request">What was asked.</param>
    /// <param name="figure">The figure it shows, which the stack owns from the call.</param>
    /// <param name="cancel">Cancels it: a waiting showing leaves the stack, one on the orb ends at the next shared keyframe.</param>
    /// <returns>How the showing ends.</returns>
    internal Task<OrbShowingResult> Add(long id, OrbShowRequest request, [Owned] OrbFigure figure, CancellationToken cancel)
    {
        OrbShowing showing = OrbShowing.Create(id, request, figure);
        Add(showing, cancel);
        return showing.Ended;
    }

    /// <summary>Sets the boot show's logo: the first showing, which the run's frames take first. Called before the window opens.</summary>
    /// <param name="figure">The boot logo's figure: its logo flipping into the logo it flips to; the stack owns it until it is taken.</param>
    /// <param name="content">What the boot logo is, as asked.</param>
    internal void Boot([Owned] OrbFigure figure, OrbContent content)
    {
        ArgumentNullException.ThrowIfNull(figure);
        if (content == null)
        {
            // Never on the stack, so it is disposed here.
            figure.Dispose();
            throw new ArgumentNullException(nameof(content));
        }

        OrbShowing boot = OrbShowing.Create(Ask(), new OrbShowRequest(content, TimeSpan.Zero, OrbPriority.Boot), figure);
        OrbShowing? replaced;
        lock (_gate)
        {
            replaced = _boot;
            _boot = boot;
        }

        replaced?.Figure?.Dispose();
    }

    /// <summary>
    /// Takes the boot show's showing, written queued: the one set (<see cref="Boot"/>), or the embedded AAIE mark flipping
    /// into itself, made now. Its figure is the taker's.
    /// </summary>
    /// <returns>The boot showing.</returns>
    internal OrbShowing TakeBoot()
    {
        OrbShowing? set;
        lock (_gate)
        {
            set = _boot;
            _boot = null;
        }

        OrbShowing boot = set ?? OrbShowing.Create(Ask(), new OrbShowRequest(BootLogo.Content(null, null), TimeSpan.Zero, OrbPriority.Boot), OrbFigures.Of(BootLogo.Content(null, null)));
        try
        {
            boot.Note("queued");
        }
        catch
        {
            // Off the stack and never handed over, so its figure is disposed here.
            boot.Figure?.Dispose();
            throw;
        }

        return boot;
    }

    /// <summary>Takes the first showing waiting: the highest priority's oldest. Its figure is the taker's.</summary>
    /// <returns>The showing, or <see langword="null"/> when none waits.</returns>
    internal OrbShowing? Take() => TakeFirst(above: null);

    /// <summary>
    /// Takes the first showing waiting when its priority is higher than a showing's on the orb, so it cuts in: looked at and
    /// taken under one lock, so a cut-in cancelled meanwhile is never half taken. Its figure is the taker's.
    /// </summary>
    /// <param name="priority">The priority of the showing on the orb.</param>
    /// <returns>The showing, or <see langword="null"/> when none higher waits.</returns>
    internal OrbShowing? TakeAbove(OrbPriority priority) => TakeFirst(priority);

    // A showing that leaves without being taken, so never drawn: its figure, the stack's, is released, and it ends Cancelled.
    private static void Drop(OrbShowing showing, string reason)
    {
        showing.Figure?.Dispose();
        showing.Finish(OrbShowingEnd.Cancelled, TimeSpan.Zero, reason);
    }

    // The first showing waiting, taken when there is one above the priority given (any, when none is given).
    private OrbShowing? TakeFirst(OrbPriority? above)
    {
        lock (_gate)
        {
            if (_waiting.Count == 0 || _waiting[0].Priority <= above)
            {
                return null;
            }

            OrbShowing first = _waiting[0];
            _waiting.RemoveAt(0);
            return first;
        }
    }

    /// <summary>A showing's caller has cancelled it: a waiting one leaves the stack now; one on the orb ends at the next shared keyframe.</summary>
    private void Withdraw(OrbShowing showing)
    {
        showing.Cancel();
        bool waiting;
        lock (_gate)
        {
            waiting = _waiting.Remove(showing);
        }

        if (waiting)
        {
            Drop(showing, "cancelled while it waited");
        }
    }
}
