// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Engine.Messages;

/// <summary>The error codes of the core↔screen channel, the same on both sides (channel.js names them too).</summary>
public static class MessageFaults
{
    /// <summary>The text was not an envelope: not JSON, a missing or unknown field, a field of the wrong type, or fields its kind does not carry.</summary>
    public const string BadEnvelope = "bad-envelope";

    /// <summary>The envelope's protocol version is not this build's.</summary>
    public const string UnsupportedVersion = "unsupported-version";

    /// <summary>No message of that name and kind comes from the sender's side.</summary>
    public const string UnknownMessage = "unknown-message";

    /// <summary>The body does not match the message's schema.</summary>
    public const string BadBody = "bad-body";

    /// <summary>The receiver understood the request and refused it, with the reason.</summary>
    public const string Refused = "refused";

    /// <summary>A response or error answered no request that is waiting.</summary>
    public const string UnknownRequest = "unknown-request";

    /// <summary>The connection ended before the request was answered.</summary>
    public const string Disconnected = "disconnected";
}
