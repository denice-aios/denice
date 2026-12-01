// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Linux.Browser;

/// <summary>A speech engine that produces PCM and word positions for one utterance at a time.</summary>
internal interface ISpeechEngine : IDisposable
{
    /// <summary>Gets the voices the engine offers (declared to Chromium through the extension).</summary>
    IReadOnlyList<SpeechVoice> Voices { get; }

    /// <summary>Synthesizes one utterance; output arrives on the sink until End or Error.</summary>
    /// <param name="request">The utterance.</param>
    /// <param name="sink">Receives its output in order.</param>
    void Speak(SpeechRequest request, ISpeechEngineSink sink);

    /// <summary>Stops the current utterance; no further output arrives for it.</summary>
    void Cancel();
}
