// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>
/// A WebSocket endpoint that a desktop run attaches to the application server. On every server attempt the server
/// accepts WebSocket connections at /platform/{Name} from the allowed origins carrying the run's token, and hands each
/// connection to <see cref="Run"/> until it closes, the endpoint is detached, or the attempt stops. An endpoint that
/// allows the application page also accepts connections from the attempt's own origin: the page that attempt serves.
/// </summary>
/// <remarks>
/// An endpoint is one run's state, kept by the server for as long as it is attached, so it is a plain record and not a
/// service (Tim: "never store a service"); what <see cref="Run"/> hands a connection to gets its services from the lookup
/// where it uses them.
/// </remarks>
/// <param name="Name">The path segment, lower-case letters only (for example "speech").</param>
/// <param name="Token">The per-run secret a connection must present; compared in constant time.</param>
/// <param name="AllowedOrigins">The exact Origin values allowed to connect (for example "chrome-extension://&lt;pinned
/// id&gt;").</param>
/// <param name="AllowsApplicationPage">Whether the application page may connect: the Origin of the server attempt that
/// accepts the connection (its own loopback address, which changes with every attempt), beside
/// <paramref name="AllowedOrigins"/>.</param>
/// <param name="Run">Runs one accepted connection until it closes or its token is cancelled.</param>
public sealed record ApplicationEndpoint(
    string Name,
    string Token,
    IReadOnlyCollection<string> AllowedOrigins,
    bool AllowsApplicationPage,
    ApplicationEndpointRun Run);
