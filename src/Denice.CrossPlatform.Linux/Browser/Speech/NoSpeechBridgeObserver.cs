// Copyright (c) Denice.ai. All rights reserved.

using System.Text.Json.Nodes;

namespace Denice.CrossPlatform.Linux.Browser;

/// <summary>The production speech bridge observer, which sees nothing; tests register their own.</summary>
internal sealed class NoSpeechBridgeObserver : ISpeechBridgeObserver
{
    /// <summary>Initializes a new instance of the <see cref="NoSpeechBridgeObserver"/> class; made only in
    /// <see cref="Registration.Register"/>.</summary>
    internal NoSpeechBridgeObserver()
    {
    }

    /// <inheritdoc />
    public void Received(string operation, JsonNode? body, double arrived)
    {
    }

    /// <inheritdoc />
    public void Dispatched(SpeechDispatch dispatch)
    {
    }
}
