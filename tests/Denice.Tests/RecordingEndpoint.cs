// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.Tests;

/// <summary>
/// A test WebSocket endpoint: it answers each message with "echo:" and the message, or "length:" and its length for a
/// message longer than 64 characters, and records in its <see cref="EndpointLog"/> how each connection ended.
/// </summary>
public static class RecordingEndpoint
{
    /// <summary>Creates the endpoint.</summary>
    /// <param name="name">Its name.</param>
    /// <param name="token">Its token.</param>
    /// <param name="origins">The origins it allows.</param>
    /// <param name="log">Where it records its connections.</param>
    /// <returns>The endpoint.</returns>
    public static ApplicationEndpoint Create(string name, string token, IReadOnlyCollection<string> origins, EndpointLog log) =>
        new(name, token, origins, AllowsApplicationPage: false, Recording(log));

    /// <summary>Creates an endpoint that the application page may connect to, beside its listed origins.</summary>
    /// <param name="name">Its name.</param>
    /// <param name="token">Its token.</param>
    /// <param name="log">Where it records its connections.</param>
    /// <returns>The endpoint.</returns>
    public static ApplicationEndpoint ForApplicationPage(string name, string token, EndpointLog log) =>
        new(name, token, [], AllowsApplicationPage: true, Recording(log));

    private static ApplicationEndpointRun Recording(EndpointLog log)
    {
        ArgumentNullException.ThrowIfNull(log);
        return (connection, cancellation) => RunAsync(log, connection, cancellation);
    }

    private static async Task RunAsync(EndpointLog log, IApplicationConnection connection, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(connection);
        log.Connected();
        try
        {
            while (await connection.ReceiveAsync(cancellation).ConfigureAwait(false) is { } message)
            {
                string reply = message.Length > 64 ? "length:" + message.Length : "echo:" + message;
                await connection.SendAsync(reply, cancellation).ConfigureAwait(false);
            }

            log.PeerClosed.TrySetResult();
        }
        catch (Exception ended) when (cancellation.IsCancellationRequested && ended is OperationCanceledException or IOException or ObjectDisposedException or System.Net.WebSockets.WebSocketException)
        {
            // How a cancelled connection ends: the receive or send is cancelled, or the closing socket fails it.
            log.Cancelled.TrySetResult();
        }
    }
}
