// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.Tests;

/// <summary>
/// A test WebSocket endpoint: it answers each message with "echo:" and the message, or "length:" and its length for a
/// message longer than 64 characters, and records in its <see cref="EndpointLog"/> how each connection ended.
/// </summary>
public sealed class RecordingEndpoint : IApplicationEndpoint
{
    private readonly EndpointLog _log;

    private RecordingEndpoint(string name, string token, IReadOnlyCollection<string> origins, EndpointLog log)
    {
        Name = name;
        Token = token;
        AllowedOrigins = origins;
        _log = log;
    }

    /// <inheritdoc />
    public string Name { get; }

    /// <inheritdoc />
    public string Token { get; }

    /// <inheritdoc />
    public IReadOnlyCollection<string> AllowedOrigins { get; }

    /// <inheritdoc />
    public bool AllowsApplicationPage { get; private init; }

    /// <summary>Creates the endpoint.</summary>
    /// <param name="name">Its name.</param>
    /// <param name="token">Its token.</param>
    /// <param name="origins">The origins it allows.</param>
    /// <param name="log">Where it records its connections.</param>
    /// <returns>The endpoint.</returns>
    public static IApplicationEndpoint Create(string name, string token, IReadOnlyCollection<string> origins, EndpointLog log) =>
        new RecordingEndpoint(name, token, origins, log ?? throw new ArgumentNullException(nameof(log)));

    /// <summary>Creates an endpoint that the application page may connect to, beside its listed origins.</summary>
    /// <param name="name">Its name.</param>
    /// <param name="token">Its token.</param>
    /// <param name="log">Where it records its connections.</param>
    /// <returns>The endpoint.</returns>
    public static IApplicationEndpoint ForApplicationPage(string name, string token, EndpointLog log) =>
        new RecordingEndpoint(name, token, [], log ?? throw new ArgumentNullException(nameof(log))) { AllowsApplicationPage = true };

    /// <inheritdoc />
    public async Task RunAsync(IApplicationConnection connection, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(connection);
        _log.Connected();
        try
        {
            while (await connection.ReceiveAsync(cancellation).ConfigureAwait(false) is { } message)
            {
                string reply = message.Length > 64 ? "length:" + message.Length : "echo:" + message;
                await connection.SendAsync(reply, cancellation).ConfigureAwait(false);
            }

            _log.PeerClosed.TrySetResult();
        }
        catch (Exception ended) when (cancellation.IsCancellationRequested && ended is OperationCanceledException or IOException or ObjectDisposedException or System.Net.WebSockets.WebSocketException)
        {
            // How a cancelled connection ends: the receive or send is cancelled, or the closing socket fails it.
            _log.Cancelled.TrySetResult();
        }
    }
}
