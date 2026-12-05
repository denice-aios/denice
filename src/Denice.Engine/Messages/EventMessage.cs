// Copyright (c) Denice.ai. All rights reserved.

using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;

namespace Denice.Engine.Messages;

/// <summary>A one-way message of the core↔screen channel, declared with <see cref="MessageType.Event{TBody}"/>.</summary>
/// <typeparam name="TBody">The body's type.</typeparam>
public sealed class EventMessage<TBody> : MessageType
{
    private readonly JsonTypeInfo<TBody> _body;

    /// <summary>Initializes a new instance of the <see cref="EventMessage{TBody}"/> class.</summary>
    /// <param name="name">The name.</param>
    /// <param name="from">The side that sends it.</param>
    /// <param name="body">The body's JSON contract.</param>
    /// <param name="retained">Whether the channel keeps its last body.</param>
    internal EventMessage(string name, MessageSide from, JsonTypeInfo<TBody> body, bool retained)
        : base(name, from, MessageKind.Event, retained, body, null) => _body = body;

    /// <summary>Writes a body as JSON.</summary>
    /// <param name="body">The body.</param>
    /// <returns>The JSON object.</returns>
    internal JsonObject Write(TBody body) => MessageJson.Write(body, _body);

    /// <summary>Reads a body from JSON, checked against its contract.</summary>
    /// <param name="body">The JSON object.</param>
    /// <returns>The body.</returns>
    /// <exception cref="MessageException">The JSON does not match the contract (<see cref="MessageFaults.BadBody"/>).</exception>
    internal TBody Read(JsonObject body) => MessageJson.Read(body, _body, Name);
}
