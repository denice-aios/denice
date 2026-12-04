// Copyright (c) Denice.ai. All rights reserved.

using System.Text.Json.Serialization;

namespace Denice.Engine.Messages;

/// <summary>What one envelope on the core↔screen channel is.</summary>
public enum MessageKind
{
    /// <summary>The core's first envelope on every connection: the protocol version and the message catalogue.</summary>
    [JsonStringEnumMemberName("welcome")]
    Welcome,

    /// <summary>A one-way message; nothing answers it.</summary>
    [JsonStringEnumMemberName("event")]
    Event,

    /// <summary>A message the other side answers once, with a response or an error carrying the same id.</summary>
    [JsonStringEnumMemberName("request")]
    Request,

    /// <summary>The answer to a request: its id and the reply body.</summary>
    [JsonStringEnumMemberName("response")]
    Response,

    /// <summary>A refusal or failure: of a request (its id), or of an envelope that could not be handled (no id).</summary>
    [JsonStringEnumMemberName("error")]
    Error,
}
