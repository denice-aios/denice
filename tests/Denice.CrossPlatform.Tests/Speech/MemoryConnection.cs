// Copyright (c) Denice.ai. All rights reserved.

using System.Threading.Channels;
using Denice.Abstractions.Contracts;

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

    private MemoryConnection(TimeProvider clock)
    {
        _clock = clock;
        Connection = Peer.For(this);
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

    /// <summary>Reads the endpoint's next message, waiting at most the limit (10 s by default).</summary>
    /// <param name="limit">How long to wait.</param>
    /// <returns>The message, or null when none came within a limit that was given.</returns>
    internal async Task<string?> NextAsync(TimeSpan? limit = null)
    {
        using var bound = new CancellationTokenSource(limit ?? TimeSpan.FromSeconds(10), _clock);
        try
        {
            return await _outgoing.Reader.ReadAsync(bound.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (limit is not null)
        {
            return null;
        }
    }

    /// <summary>The endpoint's side.</summary>
    private sealed class Peer : IApplicationConnection
    {
        private readonly MemoryConnection _owner;

        private Peer(MemoryConnection owner) => _owner = owner;

        public ValueTask<string?> ReceiveAsync(CancellationToken cancellation) => _owner._incoming.Reader.ReadAsync(cancellation);

        public ValueTask SendAsync(string message, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            _ = _owner._outgoing.Writer.TryWrite(message);
            return ValueTask.CompletedTask;
        }

        [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1859", Justification = "Contract fakes are handed back through their interface (DN0004).")]
        internal static IApplicationConnection For(MemoryConnection owner) => new Peer(owner);
    }
}
