// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Threading;
using System.Threading.Tasks;

namespace Denice.Abstractions.Contracts;

/// <summary>
/// The Diagnostics operations of the current browser, implemented by the desktop browser owner. Each audio operation runs
/// one named operation of the fixed Diagnostics browser module in the current application page, for one execution (a
/// script run's identifier), and completes when the operation is done; what the browser observed on the way (its context
/// time, sample rate, planned intervals, output timestamp and each source's end) is evidence the owner publishes, not the
/// task's result. A timeout covers activation, scheduling, the sources' end and a requested close; cancellation stops the
/// execution's sources and closes its contexts; a page replaced under an operation fails it, and the old page's objects go
/// with it. Its shared recovery observation (<see cref="WhenPageReadyAsync"/>) serves the graphics wait, the web server's
/// readiness and the <c>webengine.page</c> status.
/// </summary>
public interface IBrowserDiagnostics
{
    /// <summary>
    /// Plays a sine tone on a fresh 48 kHz audio context and completes once its source has ended and its context closed.
    /// </summary>
    /// <param name="execution">The execution the tone belongs to.</param>
    /// <param name="tone">The tone.</param>
    /// <param name="stopping">Stops the tone and closes its context.</param>
    /// <returns>A task that completes when the tone has played; it fails when the context runs at another rate, stays
    /// suspended, the page is replaced or the tone's timeout passes.</returns>
    Task ToneAsync(Guid execution, ToneSpec tone, CancellationToken stopping);

    /// <summary>
    /// Schedules a sequence on one audio context's clock and completes once every one of its sources has ended, closing the
    /// context unless it is kept open.
    /// </summary>
    /// <param name="execution">The execution the sequence and its context belong to.</param>
    /// <param name="sequence">The sequence.</param>
    /// <param name="stopping">Stops the execution's sources and closes its contexts.</param>
    /// <returns>A task that completes when the sequence has played; it fails when the context to open is already the
    /// execution's, the context to reuse is unknown or lost, the context runs at another rate or stays suspended, the page
    /// is replaced or the sequence's timeout passes.</returns>
    Task SequenceAsync(Guid execution, AudioSequence sequence, CancellationToken stopping);

    /// <summary>Closes one of the execution's named audio contexts and forgets it.</summary>
    /// <param name="execution">The execution that owns the context.</param>
    /// <param name="context">The context's name.</param>
    /// <param name="timeout">How long the close may take.</param>
    /// <param name="stopping">Stops the execution's sources and closes its contexts.</param>
    /// <returns>A task that completes once the context has closed; it fails for an unknown or lost context.</returns>
    Task CloseAudioAsync(Guid execution, string context, TimeSpan timeout, CancellationToken stopping);

    /// <summary>
    /// Records a named synchronization marker in picture and sound with the existing AvSync technique: an activation press,
    /// a second's preparation, a press that flashes the page white and starts the tone, and a trailing second.
    /// </summary>
    /// <param name="execution">The execution the marker belongs to.</param>
    /// <param name="name">The marker's name.</param>
    /// <param name="timeout">How long the whole marker may take.</param>
    /// <param name="stopping">Stops the marker.</param>
    /// <returns>A task that completes once the trailing second has passed.</returns>
    Task SyncMarkerAsync(Guid execution, string name, TimeSpan timeout, CancellationToken stopping);

    /// <summary>
    /// Waits until the application page of a revision is ready: loaded, its own screen connection present, fresh frames
    /// flowing for one second with no gap over 250 ms, and its page-input check answered. Waits for the same current
    /// revision share one check. A later failure of the page ends that readiness.
    /// </summary>
    /// <param name="pageRevision">The application page's revision, as the supervisor published it.</param>
    /// <param name="stopping">Ends the wait; it then ends with an <see cref="System.OperationCanceledException"/> whose
    /// message names the readiness condition still missing.</param>
    /// <returns>The readiness.</returns>
    Task<PageReadiness> WhenPageReadyAsync(long pageRevision, CancellationToken stopping);

    /// <summary>
    /// Lets go of everything an execution holds in the browser: its operations still under way fail, and its sources stop
    /// and its contexts close in the page. Releasing again, or an execution that holds nothing, does nothing.
    /// </summary>
    /// <param name="execution">The execution.</param>
    /// <returns>A task that completes once the execution holds nothing more.</returns>
    Task ReleaseAsync(Guid execution);
}
