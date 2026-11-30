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
    private Task<string>? _pending;

    private MemoryConnection(TimeProvider clock)
    {
        _clock = clock;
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

    /// <summary>
    /// Reads the endpoint's next message, waiting at most the limit (10 s by default). The read itself takes no
    /// cancellation: on .NET 10 a channel read whose token is cancelled while the read registers ends as cancelled and is
    /// still handed the next message, which is then lost (dotnet/runtime#132230). A read still pending when the limit
    /// passes is kept and finished by the next call, so every message the endpoint sent is read, in order.
    /// </summary>
    /// <param name="limit">How long to wait.</param>
    /// <returns>The message, or null when none came within a limit that was given.</returns>
    internal async Task<string?> NextAsync(TimeSpan? limit = null)
    {
        Task<string> read = _pending ??= _outgoing.Reader.ReadAsync().AsTask();
        if (limit is null)
        {
            await read.WaitAsync(TimeSpan.FromSeconds(10), _clock).ConfigureAwait(false);
        }
        else if (await Task.WhenAny(read, Task.Delay(limit.Value, _clock)).ConfigureAwait(false) != read)
        {
            return null;
        }

        _pending = null;
        return await read.ConfigureAwait(false);
    }
}
