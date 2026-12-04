// Copyright (c) Denice.ai. All rights reserved.

using System.Threading.Channels;
using Denice.Abstractions.Contracts;

namespace Denice.Tests;

/// <summary>The endpoint's side of a <see cref="MemoryConnection"/>: receives what the peer sent, and sends to the peer.</summary>
public sealed class MemoryAcceptedConnection : IApplicationConnection
{
    private readonly ChannelReader<string> _inbound;
    private readonly ChannelWriter<string> _outbound;

    private MemoryAcceptedConnection(ChannelReader<string> inbound, ChannelWriter<string> outbound)
    {
        _inbound = inbound;
        _outbound = outbound;
    }

    /// <summary>Creates the endpoint's side.</summary>
    /// <param name="inbound">What the peer sent.</param>
    /// <param name="outbound">Where the endpoint's messages go.</param>
    /// <returns>The connection.</returns>
    public static IApplicationConnection Create(ChannelReader<string> inbound, ChannelWriter<string> outbound) => new MemoryAcceptedConnection(inbound, outbound);

    /// <inheritdoc />
    public async ValueTask<string?> ReceiveAsync(CancellationToken cancellation)
    {
        // A completed channel is the peer's close.
        return await _inbound.WaitToReadAsync(cancellation).ConfigureAwait(false) && _inbound.TryRead(out string? message) ? message : null;
    }

    /// <inheritdoc />
    public ValueTask SendAsync(string message, CancellationToken cancellation)
    {
        _ = _outbound.TryWrite(message);
        return ValueTask.CompletedTask;
    }
}
