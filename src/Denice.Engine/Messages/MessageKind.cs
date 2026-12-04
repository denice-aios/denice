// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Engine.Messages;

/// <summary>What one envelope on the core↔screen channel is.</summary>
public enum MessageKind
{
    /// <summary>The core's first envelope on every connection: the protocol version and the message catalogue.</summary>
    Welcome,

    /// <summary>A one-way message; nothing answers it.</summary>
    Event,

    /// <summary>A message the other side answers once, with a response or an error carrying the same id.</summary>
    Request,

    /// <summary>The answer to a request: its id and the reply body.</summary>
    Response,

    /// <summary>A refusal or failure: of a request (its id), or of an envelope that could not be handled (no id).</summary>
    Error,
}
