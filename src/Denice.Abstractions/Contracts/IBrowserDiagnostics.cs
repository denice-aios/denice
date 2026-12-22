// Copyright (c) Denice.ai. All rights reserved.

using System.Threading;
using System.Threading.Tasks;

namespace Denice.Abstractions.Contracts;

/// <summary>
/// The Diagnostics operations of the current browser, implemented by the desktop browser owner. Its shared recovery
/// observation (<see cref="WhenPageReadyAsync"/>) serves the graphics wait, the web server's readiness and the
/// <c>webengine.page</c> status.
/// </summary>
public interface IBrowserDiagnostics
{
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
}
