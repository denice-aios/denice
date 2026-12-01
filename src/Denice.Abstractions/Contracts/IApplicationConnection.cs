// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>One accepted WebSocket connection, text messages only.</summary>
public interface IApplicationConnection
{
    /// <summary>Receives the next text message, or null once the peer has closed.</summary>
    /// <param name="cancellation">Cancels the receive.</param>
    /// <returns>The message, or null.</returns>
    ValueTask<string?> ReceiveAsync(CancellationToken cancellation);

    /// <summary>Sends one text message.</summary>
    /// <param name="message">The message.</param>
    /// <param name="cancellation">Cancels the send.</param>
    /// <returns>A task that completes when the message is sent.</returns>
    ValueTask SendAsync(string message, CancellationToken cancellation);
}
