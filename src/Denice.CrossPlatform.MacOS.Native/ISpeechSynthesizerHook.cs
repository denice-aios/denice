// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>
/// The AVSpeechSynthesizer hook: the one owner of AVFAudio (the <c>AVSpeech*</c> class family) in the native owner table
/// (core-layering design §2). It replaces AVSpeechSynthesizer's speaking methods with trampolines that report to an
/// <see cref="ISpeechSynthesizerTarget"/>, renders an utterance into that target through
/// <c>writeUtterance:toBufferCallback:toMarkerCallback:</c> with its own global blocks, keeps the client's delegate while it
/// renders, and tells that delegate the events the target decides are due. Every Objective-C message about speech goes
/// through it, so the redirection logic holds no pointers or callback addresses.
/// </summary>
public interface ISpeechSynthesizerHook
{
    /// <summary>Gets a value indicating whether Objective-C dispatch reaches every replacement.</summary>
    bool DispatchReachesReplacements { get; }

    /// <summary>
    /// Loads AVFAudio and replaces AVSpeechSynthesizer's speaking methods, once per process. The private TextToSpeech
    /// category attaches lazily, so one synthesizer is created first and every listed entry is replaced.
    /// </summary>
    /// <param name="target">Receives the replaced calls and the render callbacks.</param>
    /// <returns>The method entries replaced.</returns>
    int Install(ISpeechSynthesizerTarget target);

    /// <summary>Replaces the entries that a category attached after <see cref="Install"/> hid again.</summary>
    /// <returns>The entries replaced now.</returns>
    int ReapplyReplacements();

    /// <summary>
    /// Makes the hook's proxy the synthesizer's delegate, remembering the client's own, and renders the utterance into the
    /// target's <see cref="ISpeechSynthesizerTarget.OnSamples"/> and <see cref="ISpeechSynthesizerTarget.OnWordMarker"/>;
    /// the <c>speakUtterance:</c> the render makes on this thread reaches the original implementation.
    /// </summary>
    /// <param name="synthesizer">The synthesizer.</param>
    /// <param name="utterance">The utterance.</param>
    void Render(Handle synthesizer, Handle utterance);

    /// <summary>Gives the synthesizer back the client's delegate, when one was remembered.</summary>
    /// <param name="synthesizer">The synthesizer.</param>
    void RestoreDelegate(Handle synthesizer);

    /// <summary>Main thread: tells the client's delegate a speech event, when it responds to it.</summary>
    /// <param name="speechEvent">The event.</param>
    /// <param name="synthesizer">The synthesizer.</param>
    /// <param name="utterance">The utterance.</param>
    /// <returns>Whether the delegate was told.</returns>
    bool Notify(SpeechEvent speechEvent, Handle synthesizer, Handle utterance);

    /// <summary>Main thread: tells the client's delegate that a word is about to be spoken, when it responds to it.</summary>
    /// <param name="synthesizer">The synthesizer.</param>
    /// <param name="range">The word's characters.</param>
    /// <param name="utterance">The utterance.</param>
    /// <returns>Whether the delegate was told.</returns>
    bool NotifyWord(Handle synthesizer, TextRange range, Handle utterance);

    /// <summary>Releases an utterance the target was handed in <see cref="ISpeechSynthesizerTarget.OnSpeakRequested"/>.</summary>
    /// <param name="utterance">The utterance.</param>
    void ReleaseUtterance(Handle utterance);
}
