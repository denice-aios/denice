// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Threading;
using System.Threading.Tasks;

namespace Denice.Abstractions.Contracts;

/// <summary>
/// The crash and its matching wait a Diagnostics script runs on one component: one contract for every component, each
/// registered under its own interface (<see cref="IGraphicsDiagnostics"/>, <see cref="IApplicationDiagnostics"/>) by the
/// component's existing owner. A crash requests the failure and returns once the request is accepted; the matching wait
/// observes that failure and the component's recovery, which the component's own recovery code performs and reports.
/// </summary>
public interface IComponentDiagnostics
{
    /// <summary>
    /// Arms observation of the live target's identity, then requests its failure, and returns once the request is
    /// accepted. The watch is disposed when the request fails.
    /// </summary>
    /// <param name="stopping">The script's stop.</param>
    /// <returns>The watch the matching wait uses; disposing it releases the observation only.</returns>
    /// <exception cref="InvalidOperationException">There is no live target to fail.</exception>
    RecoveryWatch Crash(CancellationToken stopping);

    /// <summary>
    /// Waits until the component passes its readiness checks: after a crash (<paramref name="after"/>), only once the
    /// watched target's loss is observed and its replacement is ready; without one, once the current component is ready.
    /// An earlier Up never completes a wait that follows a crash.
    /// </summary>
    /// <param name="after">The watch the crash before it returned, or <see langword="null"/> for a wait without a crash.</param>
    /// <param name="timeout">How long the whole wait may take, every check included; greater than zero.</param>
    /// <param name="stopping">The script's stop.</param>
    /// <returns>The evidence of the failure and the recovery.</returns>
    /// <exception cref="TimeoutException">The timeout passed first; its message is the readiness condition still missing.</exception>
    /// <exception cref="OperationCanceledException">The script was stopped.</exception>
    Task<RecoveryEvidence> WaitAsync(RecoveryWatch? after, TimeSpan timeout, CancellationToken stopping);
}
