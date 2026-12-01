// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>
/// The AVSpeechSynthesizer hook: the one owner of AVFAudio (the <c>AVSpeech*</c> class family) in the native owner table
/// (core-layering design §2). It replaces AVSpeechSynthesizer's speaking methods with trampolines that report to an
/// <see cref="ISpeechSynthesizerTarget"/>, renders utterances through
/// <c>writeUtterance:toBufferCallback:toMarkerCallback:</c> with its own global blocks, and reads rendered buffers, so the
/// redirection logic holds no pointers or callback addresses.
/// </summary>
internal interface ISpeechSynthesizerHook
{
    /// <summary>Gets the delegate that stands in for the client's while the hook renders an utterance.</summary>
    nint ProxyDelegate { get; }

    /// <summary>Gets a value indicating whether Objective-C dispatch reaches every replacement.</summary>
    bool DispatchReachesReplacements { get; }

    /// <summary>
    /// Loads AVFAudio and replaces AVSpeechSynthesizer's speaking methods, once per process. The private TextToSpeech
    /// category attaches lazily, so one synthesizer is created first and every listed entry is replaced.
    /// </summary>
    /// <param name="target">Receives the replaced calls and the render callbacks.</param>
    /// <returns>The method entries replaced.</returns>
    int Install(ISpeechSynthesizerTarget target);

    /// <summary>Replaces the entries a category attached after <see cref="Install"/> hid again.</summary>
    /// <returns>The entries replaced now.</returns>
    int ReapplyReplacements();

    /// <summary>
    /// Renders an utterance with the hook's buffer and marker callbacks; the <c>speakUtterance:</c> the render makes on this
    /// thread reaches the original implementation.
    /// </summary>
    /// <param name="synthesizer">The synthesizer.</param>
    /// <param name="utterance">The utterance.</param>
    void WriteUtterance(nint synthesizer, nint utterance);

    /// <summary>Reads a rendered buffer's format.</summary>
    /// <param name="buffer">The <c>AVAudioPCMBuffer</c>.</param>
    /// <returns>Its format.</returns>
    SpeechBufferFormat ReadFormat(nint buffer);

    /// <summary>Copies a rendered buffer's first channel as float samples.</summary>
    /// <param name="buffer">The <c>AVAudioPCMBuffer</c>.</param>
    /// <param name="commonFormat">Its common format, from <see cref="ReadFormat"/>.</param>
    /// <param name="samples">Receives the samples; its length is the frames to copy.</param>
    /// <returns><see langword="false"/> when the common format is neither 32-bit float nor 16-bit integer.</returns>
    bool CopyFirstChannel(nint buffer, long commonFormat, Span<float> samples);
}
