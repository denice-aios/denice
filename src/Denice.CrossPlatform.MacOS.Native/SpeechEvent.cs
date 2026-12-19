// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>A speech event the client's delegate is told about.</summary>
public enum SpeechEvent
{
    /// <summary>The utterance started playing (<c>speechSynthesizer:didStartSpeechUtterance:</c>).</summary>
    Started,

    /// <summary>The utterance finished playing (<c>speechSynthesizer:didFinishSpeechUtterance:</c>).</summary>
    Finished,

    /// <summary>The utterance was stopped (<c>speechSynthesizer:didCancelSpeechUtterance:</c>).</summary>
    Cancelled,
}
