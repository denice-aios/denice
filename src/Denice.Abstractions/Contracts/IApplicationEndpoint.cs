// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>
/// A WebSocket endpoint that a desktop run attaches to the application server. On every server attempt the server
/// accepts WebSocket connections at /platform/{Name} from the allowed origins carrying the run's token, and hands each
/// connection to the endpoint until it closes, the endpoint is detached, or the attempt stops. An endpoint that allows the
/// application page also accepts connections from the attempt's own origin: the page that attempt serves.
/// </summary>
public interface IApplicationEndpoint
{
    /// <summary>Gets the path segment, lower-case letters only (for example "speech").</summary>
    string Name { get; }

    /// <summary>Gets the per-run secret a connection must present; compared in constant time.</summary>
    string Token { get; }

    /// <summary>Gets the exact Origin values allowed to connect (for example "chrome-extension://&lt;pinned id&gt;").</summary>
    IReadOnlyCollection<string> AllowedOrigins { get; }

    /// <summary>
    /// Gets a value indicating whether the application page may connect: the Origin of the server attempt that accepts the
    /// connection (its own loopback address, which changes with every attempt), beside <see cref="AllowedOrigins"/>.
    /// </summary>
    bool AllowsApplicationPage { get; }

    /// <summary>Runs one accepted connection until it closes or the token is cancelled.</summary>
    /// <param name="connection">The connection.</param>
    /// <param name="cancellation">Cancelled on detach or when the server attempt stops.</param>
    /// <returns>A task that completes when the endpoint is done with the connection.</returns>
    Task RunAsync(IApplicationConnection connection, CancellationToken cancellation);
}
