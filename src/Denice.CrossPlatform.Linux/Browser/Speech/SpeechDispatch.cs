// Copyright (c) Denice.ai. All rights reserved.

using System.Text.Json.Nodes;

namespace Denice.CrossPlatform.Linux.Browser;

/// <summary>One event pushed to the extension, which sends it to the page with chrome.ttsEngine's sendTtsEvent.</summary>
/// <param name="Sequence">Its number across the browser's run, from 1.</param>
/// <param name="Utterance">The extension's utterance number.</param>
/// <param name="Event">The event.</param>
/// <param name="Dispatched">The host time in milliseconds at which the bridge took it to push.</param>
internal sealed record SpeechDispatch(int Sequence, int Utterance, SpeechEvent Event, double Dispatched)
{
    /// <summary>Gets the message the extension receives.</summary>
    /// <returns>The JSON object.</returns>
    internal JsonObject ToJson() => new()
    {
        ["seq"] = Sequence,
        ["id"] = Utterance,
        ["type"] = Event.Type,
        ["charIndex"] = Event.CharIndex,
        ["length"] = Event.Length,
        ["errorMessage"] = Event.Message,
    };
}
