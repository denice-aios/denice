// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Linux.Browser;

/// <summary>Receives an utterance's output in order.</summary>
internal interface ISpeechEngineSink
{
    /// <summary>Receives the next mono samples of the utterance.</summary>
    /// <param name="mono">The 16-bit mono samples.</param>
    /// <param name="sampleRate">Their rate, the same for the whole utterance.</param>
    void OnSamples(ReadOnlySpan<short> mono, int sampleRate);

    /// <summary>Receives one word's position.</summary>
    /// <param name="sampleOffset">The utterance's sample, counted from its first at the engine's rate, where the word starts.</param>
    /// <param name="charIndex">The word's first UTF-16 index in the utterance text.</param>
    /// <param name="charLength">The word's length in UTF-16 units.</param>
    void OnWord(long sampleOffset, int charIndex, int charLength);

    /// <summary>Receives the end of the utterance: every sample has been delivered.</summary>
    void OnEnd();

    /// <summary>Receives a failure; no further output arrives for the utterance.</summary>
    /// <param name="message">What failed.</param>
    void OnError(string message);
}
