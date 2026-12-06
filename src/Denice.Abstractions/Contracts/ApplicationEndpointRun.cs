// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>
/// Runs one connection an <see cref="ApplicationEndpoint"/> accepted, until it closes or the token is cancelled.
/// </summary>
/// <param name="connection">The connection.</param>
/// <param name="cancellation">Cancelled on detach or when the server attempt stops.</param>
/// <returns>A task that completes when the endpoint is done with the connection.</returns>
public delegate Task ApplicationEndpointRun(IApplicationConnection connection, CancellationToken cancellation);
