// Copyright (c) Denice.ai. All rights reserved.

using System.Threading.Channels;
using Denice.Abstractions.Contracts;
using Denice.TestHelpers;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// An in-memory application connection for running an endpoint without a server: the test delivers the peer's messages
/// (null closes the peer) and reads what the endpoint sent.
/// </summary>
internal sealed class MemoryConnection
{
    private readonly Channel<string?> _incoming = Channel.CreateUnbounded<string?>();
    private readonly Channel<string> _outgoing = Channel.CreateUnbounded<string>();
    private readonly TimeProvider _clock;
    private readonly PendingChannelRead<string> _outgoingRead;

    private MemoryConnection(TimeProvider clock)
    {
        _clock = clock;
        _outgoingRead = new PendingChannelRead<string>(_outgoing.Reader);
        Connection = ChannelConnection.Create(_incoming.Reader, _outgoing.Writer);
    }

    /// <summary>Gets the endpoint's side of the connection.</summary>
    internal IApplicationConnection Connection { get; }

    /// <summary>Creates a connection.</summary>
    /// <param name="clock">The clock that bounds <see cref="NextAsync"/>.</param>
    /// <returns>The connection.</returns>
    internal static MemoryConnection Create(TimeProvider clock) => new(clock);

    /// <summary>Delivers one message from the peer, or null to close the peer.</summary>
    /// <param name="message">The message, or null.</param>
    internal void Deliver(string? message) => _incoming.Writer.TryWrite(message);

    /// <summary>Reads the endpoint's next message, waiting at most the limit (10 s by default); see <see cref="PendingChannelRead{T}"/>.</summary>
    /// <param name="limit">How long to wait.</param>
    /// <returns>The message, or null when none came within a limit that was given.</returns>
    internal async Task<string?> NextAsync(TimeSpan? limit = null)
    {
        using var bound = new CancellationTokenSource(limit ?? TimeSpan.FromSeconds(10), _clock);
        try
        {
            return await _outgoingRead.ReadAsync(bound.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (limit is not null)
        {
            return null;
        }
    }
}
