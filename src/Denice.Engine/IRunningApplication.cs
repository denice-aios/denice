// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Engine;

/// <summary>One running application server attempt.</summary>
internal interface IRunningApplication : IAsyncDisposable
{
    /// <summary>Gets the address the server listens on.</summary>
    Uri Address { get; }

    /// <summary>Gets a token cancelled when the server's host begins shutting down by itself.</summary>
    CancellationToken Stopping { get; }

    /// <summary>Asks the server's health endpoint whether it is ready.</summary>
    /// <param name="timeout">How long the probe may take.</param>
    /// <param name="cancellation">Cancels the probe.</param>
    /// <returns>Whether the server answered ready within the timeout.</returns>
    Task<bool> ProbeAsync(TimeSpan timeout, CancellationToken cancellation);

    /// <summary>
    /// Requests that this host stop underneath its supervisor, as a Diagnostics crash asks: the stop is queued and the host
    /// is not disposed; its <see cref="Stopping"/> token is cancelled, and the supervisor tears it down and replaces it.
    /// </summary>
    void RequestFailure();
}
