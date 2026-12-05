// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Linux.Browser;

/// <summary>A speech engine that produces PCM and word positions for one utterance at a time.</summary>
internal interface ISpeechEngine : IDisposable
{
    /// <summary>Gets the voices the engine offers (declared to Chromium through the extension).</summary>
    IReadOnlyList<SpeechVoice> Voices { get; }

    /// <summary>
    /// Synthesizes one utterance; its output arrives in order on the utterance (<see cref="SpeechUtterance.OnSamples"/>,
    /// <see cref="SpeechUtterance.OnWord"/>), until <see cref="SpeechUtterance.OnEnd"/> or <see cref="SpeechUtterance.OnError"/>,
    /// from any thread.
    /// </summary>
    /// <param name="request">The utterance.</param>
    /// <param name="utterance">Receives its output in order.</param>
    void Speak(SpeechRequest request, SpeechUtterance utterance);

    /// <summary>Stops the current utterance; no further output arrives for it.</summary>
    void Cancel();
}
