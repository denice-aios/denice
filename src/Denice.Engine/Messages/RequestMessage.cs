// Copyright (c) Denice.ai. All rights reserved.

using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;

namespace Denice.Engine.Messages;

/// <summary>
/// A message of the core↔screen channel that the other side answers once, declared with
/// <see cref="MessageType.Request{TBody, TReply}"/>.
/// </summary>
/// <typeparam name="TBody">The body's type.</typeparam>
/// <typeparam name="TReply">The reply's type.</typeparam>
public sealed class RequestMessage<TBody, TReply> : MessageType
{
    private readonly JsonTypeInfo<TBody> _body;
    private readonly JsonTypeInfo<TReply> _reply;

    /// <summary>Initializes a new instance of the <see cref="RequestMessage{TBody, TReply}"/> class.</summary>
    /// <param name="name">The name.</param>
    /// <param name="from">The side that asks.</param>
    /// <param name="body">The body's JSON contract.</param>
    /// <param name="reply">The reply's JSON contract.</param>
    internal RequestMessage(string name, MessageSide from, JsonTypeInfo<TBody> body, JsonTypeInfo<TReply> reply)
        : base(name, from, MessageKind.Request, false, body, reply)
    {
        _body = body;
        _reply = reply;
    }

    /// <summary>Writes a body as JSON.</summary>
    /// <param name="body">The body.</param>
    /// <returns>The JSON object.</returns>
    internal JsonObject Write(TBody body) => MessageJson.Write(body, _body);

    /// <summary>Reads a body from JSON, checked against its contract.</summary>
    /// <param name="body">The JSON object.</param>
    /// <returns>The body.</returns>
    /// <exception cref="MessageException">The JSON does not match the contract (<see cref="MessageFaults.BadBody"/>).</exception>
    internal TBody Read(JsonObject body) => MessageJson.Read(body, _body, Name);

    /// <summary>Writes a reply as JSON.</summary>
    /// <param name="reply">The reply.</param>
    /// <returns>The JSON object.</returns>
    internal JsonObject WriteReply(TReply reply) => MessageJson.Write(reply, _reply);

    /// <summary>Reads a reply from JSON, checked against its contract.</summary>
    /// <param name="reply">The JSON object.</param>
    /// <returns>The reply.</returns>
    /// <exception cref="MessageException">The JSON does not match the contract (<see cref="MessageFaults.BadBody"/>).</exception>
    internal TReply ReadReply(JsonObject reply) => MessageJson.Read(reply, _reply, Name + " reply");
}
