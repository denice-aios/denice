// Copyright (c) Denice.ai. All rights reserved.

using System.Text.Json.Nodes;

namespace Denice.Engine.Messages;

/// <summary>
/// One message on the core↔screen channel: one WebSocket text frame of JSON, for example
/// <c>{"v":1,"kind":"request","id":7,"name":"diagnostics.show","body":{"card":"os"}}</c>. A welcome carries a body; an
/// event a name and a body; a request an id, a name and a body; a response its request's id and the reply body; an error
/// its request's id when it answers one, and the error.
/// </summary>
/// <param name="V">The protocol version, <see cref="ScreenProtocol.Version"/>.</param>
/// <param name="Kind">What the envelope is.</param>
/// <param name="Id">The request's id, numbered by the side that sent the request.</param>
/// <param name="Name">The message's name, from the catalogue.</param>
/// <param name="Body">The message's body, checked against its schema.</param>
/// <param name="Error">The error.</param>
internal sealed record Envelope(int V, MessageKind Kind, long? Id = null, string? Name = null, JsonObject? Body = null, MessageFault? Error = null)
{
    /// <summary>Gets a value indicating whether the envelope carries exactly the fields its kind needs.</summary>
    internal bool IsWellFormed => Kind switch
    {
        MessageKind.Welcome => Id is null && Name is null && Body is not null && Error is null,
        MessageKind.Event => Id is null && Name is not null && Body is not null && Error is null,
        MessageKind.Request => Id is not null && Name is not null && Body is not null && Error is null,
        MessageKind.Response => Id is not null && Name is null && Body is not null && Error is null,
        MessageKind.Error => Name is null && Body is null && Error is not null,
        _ => false,
    };
}
