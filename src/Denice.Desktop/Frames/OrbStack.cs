// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.Desktop.Frames;

/// <summary>
/// The showings waiting their turn on the orb's display stack (<see cref="IOrbDisplay"/>): highest priority first, first
/// come first served within a priority, taken by the run's frames (<see cref="OrbStage"/>). The boot show is the first
/// showing (<see cref="Boot"/>): the boot logo, set before the window opens, which the frames take first
/// (<see cref="TakeBoot"/>). While a showing asked for is still being made, the stack says so (<see cref="Building"/>), so the
/// boot show can wait for it (<see cref="OrbStage"/>). Cancelling a waiting showing takes it off the stack; a showing on the orb is ended by the
/// frames at their next shared keyframe. Registered once in the desktop's Registration.Register. Thread-safe.
/// </summary>
internal sealed class OrbStack
{
    private static readonly Lazy<OrbFigure> EmbeddedBoot = new(() => OrbFigures.Of(BootLogo.Content(null, null)));
    private readonly Lock _gate = new();
    private readonly List<OrbShowing> _waiting = [];
    private OrbShowing? _boot;
    private long _asked;
    private int _building;

    /// <summary>Initializes a new instance of the <see cref="OrbStack"/> class: the one stack, made only in the desktop's Register method.</summary>
    internal OrbStack()
    {
    }

    /// <summary>
    /// Gets a value indicating whether a showing has been asked for and is still being made (its figure built), so it is
    /// not on the stack yet. Read before <see cref="Take"/>: a showing made in between is then on the stack.
    /// </summary>
    internal bool Building => Volatile.Read(ref _building) > 0;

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
        lock (_gate)
        {
            int at = _waiting.FindIndex(waiting => waiting.Priority < showing.Priority);
            _waiting.Insert(at < 0 ? _waiting.Count : at, showing);
        }

        showing.Note("queued");
        if (cancel.CanBeCanceled)
        {
            CancellationTokenRegistration watch = cancel.Register(() => Withdraw(showing));
            _ = showing.Ended.ContinueWith(_ => watch.Dispose(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }

    /// <summary>Sets the boot show's logo: the first showing, which the run's frames take first. Called before the window opens.</summary>
    /// <param name="figure">The boot logo's figure: its logo flipping into the logo it flips to.</param>
    /// <param name="content">What the boot logo is, as asked.</param>
    internal void Boot(OrbFigure figure, OrbContent content)
    {
        ArgumentNullException.ThrowIfNull(figure);
        ArgumentNullException.ThrowIfNull(content);
        OrbShowing boot = OrbShowing.Create(Ask(), new OrbShowRequest(content, TimeSpan.Zero, OrbPriority.Boot), figure);
        lock (_gate)
        {
            _boot = boot;
        }
    }

    /// <summary>Takes the boot show's showing, written queued: the one set (<see cref="Boot"/>), or the embedded AAIE mark flipping into itself.</summary>
    /// <returns>The boot showing.</returns>
    internal OrbShowing TakeBoot()
    {
        OrbShowing boot;
        lock (_gate)
        {
            boot = _boot ?? OrbShowing.Create(Ask(), new OrbShowRequest(BootLogo.Content(null, null), TimeSpan.Zero, OrbPriority.Boot), EmbeddedBoot.Value);
            _boot = null;
        }

        boot.Note("queued");
        return boot;
    }

    /// <summary>Gets the priority of the first showing waiting, without taking it.</summary>
    /// <returns>The priority, or <see langword="null"/> when none waits.</returns>
    internal OrbPriority? NextPriority()
    {
        lock (_gate)
        {
            return _waiting.Count > 0 ? _waiting[0].Priority : null;
        }
    }

    /// <summary>Takes the first showing waiting: the highest priority's oldest.</summary>
    /// <returns>The showing, or <see langword="null"/> when none waits.</returns>
    internal OrbShowing? Take()
    {
        lock (_gate)
        {
            if (_waiting.Count == 0)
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
            showing.Finish(OrbShowingEnd.Cancelled, TimeSpan.Zero, "cancelled while it waited");
        }
    }
}
