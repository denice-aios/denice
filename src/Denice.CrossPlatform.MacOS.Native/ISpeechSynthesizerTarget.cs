// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>
/// What <see cref="ISpeechSynthesizerHook"/>'s replaced AVSpeechSynthesizer methods and its render callbacks report, already
/// read into managed values. A synthesizer or utterance arrives as an opaque <see cref="Handle"/> that only
/// <see cref="ISpeechSynthesizerHook"/> reads; an utterance handle holds a retained utterance until it is given back with
/// <see cref="ISpeechSynthesizerHook.ReleaseUtterance"/>. Members must not throw.
/// </summary>
public interface ISpeechSynthesizerTarget
{
    /// <summary>Gets a value indicating whether speech is rendering, waiting to finish, or queued (<c>isSpeaking</c>).</summary>
    bool IsSpeaking { get; }

    /// <summary>Handles <c>speakUtterance:</c> from any client but the hook's own render.</summary>
    /// <param name="synthesizer">The synthesizer.</param>
    /// <param name="utterance">The utterance, already retained for the target.</param>
    void OnSpeakRequested(Handle synthesizer, Handle utterance);

    /// <summary>Handles <c>stopSpeakingAtBoundary:</c>.</summary>
    /// <param name="synthesizer">The synthesizer.</param>
    /// <returns>The BOOL to return.</returns>
    bool OnStopRequested(Handle synthesizer);

    /// <summary>Handles <c>pauseSpeakingAtBoundary:</c>.</summary>
    /// <returns>The BOOL to return.</returns>
    bool OnPauseRequested();

    /// <summary>Handles <c>continueSpeaking</c>.</summary>
    /// <returns>The BOOL to return.</returns>
    bool OnContinueRequested();

    /// <summary>Receives one rendered buffer's first channel as float samples. The span is valid only for this call.</summary>
    /// <param name="samples">The samples; its length is the buffer's frames.</param>
    /// <param name="format">The buffer's format.</param>
    void OnSamples(ReadOnlySpan<float> samples, SpeechBufferFormat format);

    /// <summary>Receives a rendered buffer whose common format is neither 32-bit float nor 16-bit integer; it is not read.</summary>
    /// <param name="format">The buffer's format.</param>
    /// <param name="frames">The buffer's frames.</param>
    void OnUnsupportedSamples(SpeechBufferFormat format, int frames);

    /// <summary>Receives the empty buffer that ends a render.</summary>
    void OnRenderEnded();

    /// <summary>Receives one word marker of the render.</summary>
    /// <param name="range">The word's characters.</param>
    /// <param name="byteSampleOffset">The word's offset in the rendered audio, in bytes.</param>
    void OnWordMarker(TextRange range, long byteSampleOffset);

    /// <summary>Receives the proxy delegate's word-range event while the hook renders an utterance.</summary>
    /// <param name="range">The characters about to be spoken.</param>
    void OnWillSpeak(TextRange range);
}
