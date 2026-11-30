// Copyright (c) Denice.ai. All rights reserved.

using System.Text.Json.Nodes;

namespace Denice.CrossPlatform.Linux.Browser;

/// <summary>Sees what the speech bridge receives from and pushes to the extension; tests record it, the product sets none.</summary>
internal interface ISpeechBridgeObserver
{
    /// <summary>Sees one message from the extension.</summary>
    /// <param name="operation">The message's op: speak, pause, resume, stop, log or keepalive.</param>
    /// <param name="body">The whole message, or null when it was JSON null.</param>
    /// <param name="arrived">The host time in milliseconds at which it arrived.</param>
    void Received(string operation, JsonNode? body, double arrived);

    /// <summary>Sees one event pushed to the extension.</summary>
    /// <param name="dispatch">The event.</param>
    void Dispatched(SpeechDispatch dispatch);
}
