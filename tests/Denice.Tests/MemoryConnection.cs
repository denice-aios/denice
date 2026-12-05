// Copyright (c) Denice.ai. All rights reserved.

using System.Text.Json.Nodes;
using System.Threading.Channels;
using Denice.Abstractions.Contracts;

namespace Denice.Tests;

/// <summary>
/// The far end of an accepted connection held in memory: what the test sends is what the endpoint receives on
/// <see cref="Connection"/>, and what the endpoint sends the test reads in order. Closing it is the peer closing: the
/// endpoint's next receive answers null.
/// </summary>
public sealed class MemoryConnection
{
    private readonly Channel<string> _toEndpoint = Channel.CreateUnbounded<string>();
    private readonly Channel<string> _fromEndpoint = Channel.CreateUnbounded<string>();

    /// <summary>Initializes a new instance of the <see cref="MemoryConnection"/> class.</summary>
    public MemoryConnection() => Connection = MemoryAcceptedConnection.Create(_toEndpoint.Reader, _fromEndpoint.Writer);

    /// <summary>Gets the endpoint's side of the connection.</summary>
    public IApplicationConnection Connection { get; }

    /// <summary>Sends text to the endpoint, as the peer.</summary>
    /// <param name="message">The text.</param>
    public void Send(string message) => _toEndpoint.Writer.TryWrite(message);

    /// <summary>Sends JSON to the endpoint, as the peer.</summary>
    /// <param name="message">The JSON.</param>
    public void Send(JsonNode message)
    {
        ArgumentNullException.ThrowIfNull(message);
        Send(message.ToJsonString());
    }

    /// <summary>Reads the next text the endpoint sent, waiting for it.</summary>
    /// <returns>The text.</returns>
    public async Task<string> NextTextAsync() => await _fromEndpoint.Reader.ReadAsync().ConfigureAwait(false);

    /// <summary>Reads the next JSON object the endpoint sent, waiting for it.</summary>
    /// <returns>The object.</returns>
    public async Task<JsonObject> NextAsync() => JsonNode.Parse(await NextTextAsync().ConfigureAwait(false))!.AsObject();

    /// <summary>Closes the connection, as the peer.</summary>
    public void Close() => _toEndpoint.Writer.TryComplete();
}
