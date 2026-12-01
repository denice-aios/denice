// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Denice.Abstractions.Contracts;

namespace Denice.TestHelpers;

/// <summary>
/// An application connection over two in-memory channels, for running an endpoint without a server: it receives what the
/// test writes to the incoming channel (null closes the peer) and writes what the endpoint sends to the outgoing channel.
/// </summary>
public sealed class ChannelConnection : IApplicationConnection
{
    private readonly PendingChannelRead<string?> incoming;
    private readonly ChannelWriter<string> outgoing;

    private ChannelConnection(ChannelReader<string?> incoming, ChannelWriter<string> outgoing)
    {
        this.incoming = new PendingChannelRead<string?>(incoming);
        this.outgoing = outgoing;
    }

    /// <summary>Creates the connection.</summary>
    /// <param name="incoming">The peer's messages, null closing the peer.</param>
    /// <param name="outgoing">Where the endpoint's messages go.</param>
    /// <returns>The connection.</returns>
    public static IApplicationConnection Create(ChannelReader<string?> incoming, ChannelWriter<string> outgoing) =>
        new ChannelConnection(incoming ?? throw new ArgumentNullException(nameof(incoming)), outgoing ?? throw new ArgumentNullException(nameof(outgoing)));

    /// <inheritdoc />
    public ValueTask<string?> ReceiveAsync(CancellationToken cancellation) => new(incoming.ReadAsync(cancellation));

    /// <inheritdoc />
    public ValueTask SendAsync(string message, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        _ = outgoing.TryWrite(message);
        return ValueTask.CompletedTask;
    }
}
