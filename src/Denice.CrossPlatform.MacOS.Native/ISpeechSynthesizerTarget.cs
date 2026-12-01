// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>
/// What <see cref="ISpeechSynthesizerHook"/>'s replaced AVSpeechSynthesizer methods and its render callbacks report, each
/// already translated from its native arguments. The synthesizer, utterance, buffer and marker arguments are Objective-C
/// references, read through <see cref="IObjectiveCRuntime"/> and the hook. Members must not throw.
/// </summary>
internal interface ISpeechSynthesizerTarget
{
    /// <summary>Gets a value indicating whether speech is rendering, waiting to finish, or queued (<c>isSpeaking</c>).</summary>
    bool IsSpeaking { get; }

    /// <summary>Handles <c>speakUtterance:</c> from any client but the hook's own render.</summary>
    /// <param name="synthesizer">The synthesizer.</param>
    /// <param name="utterance">The utterance.</param>
    void Speak(nint synthesizer, nint utterance);

    /// <summary>Handles <c>stopSpeakingAtBoundary:</c>.</summary>
    /// <param name="synthesizer">The synthesizer.</param>
    /// <returns>The BOOL to return.</returns>
    bool Stop(nint synthesizer);

    /// <summary>Handles <c>pauseSpeakingAtBoundary:</c>.</summary>
    /// <returns>The BOOL to return.</returns>
    bool Pause();

    /// <summary>Handles <c>continueSpeaking</c>.</summary>
    /// <returns>The BOOL to return.</returns>
    bool Continue();

    /// <summary>Receives one rendered <c>AVAudioPCMBuffer</c>, or the empty buffer that ends a render.</summary>
    /// <param name="buffer">The buffer.</param>
    void OnBuffer(nint buffer);

    /// <summary>Receives the render's <c>AVSpeechSynthesisMarker</c> array.</summary>
    /// <param name="markers">The markers.</param>
    void OnMarkers(nint markers);

    /// <summary>Receives the proxy delegate's word-range event while the hook renders an utterance.</summary>
    /// <param name="range">The character range about to be spoken.</param>
    void OnWillSpeak(CocoaRange range);
}
