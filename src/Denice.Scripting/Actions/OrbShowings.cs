// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace Denice.Scripting.Actions;

/// <summary>
/// The showings a diagnostics script has asked the orb for that have not ended (<see cref="OrbActions"/>), each by the
/// cancellation that ends it, so <c>orb.clear</c> can end them all. Registered once in the script language's Register
/// method. Thread-safe.
/// </summary>
internal sealed class OrbShowings
{
    private readonly Lock _gate = new();
    private readonly HashSet<CancellationTokenSource> _open = [];

    /// <summary>Initializes a new instance of the <see cref="OrbShowings"/> class: made only in the Register method.</summary>
    internal OrbShowings()
    {
    }

    /// <summary>Keeps a showing's cancellation while it has not ended.</summary>
    /// <param name="showing">The cancellation that ends the showing.</param>
    internal void Open(CancellationTokenSource showing)
    {
        lock (_gate)
        {
            _open.Add(showing);
        }
    }

    /// <summary>Lets a showing's cancellation go once the showing has ended.</summary>
    /// <param name="showing">The cancellation.</param>
    internal void Close(CancellationTokenSource showing)
    {
        lock (_gate)
        {
            _open.Remove(showing);
        }
    }

    /// <summary>
    /// Ends a showing whose step was interrupted before the orb answered: it is taken off the list and cancelled, so the
    /// orb ends it even when the run's stop has not yet reached its linked cancellation, which is released with the step.
    /// </summary>
    /// <param name="showing">The cancellation the showing was opened with.</param>
    internal void Cancel(CancellationTokenSource showing)
    {
        // Cancelled under the gate, as Clear cancels: the step releases the source only once this returns, so no
        // cancellation reaches a released source.
        lock (_gate)
        {
            _open.Remove(showing);
            showing.Cancel();
        }
    }

    /// <summary>Ends every showing the script asked for that has not ended: each is cancelled.</summary>
    /// <returns>How many were cancelled.</returns>
    internal int Clear()
    {
        // Each is cancelled under the gate: a step releases its source only after Close or Cancel, which wait on the gate,
        // so a showing whose step ends meanwhile is never cancelled once released.
        lock (_gate)
        {
            CancellationTokenSource[] open = [.. _open];
            _open.Clear();
            foreach (CancellationTokenSource showing in open)
            {
                showing.Cancel();
            }

            return open.Length;
        }
    }
}
