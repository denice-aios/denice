// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>
/// An <c>AVSpeechUtterance</c> as <see cref="ISpeechSynthesizerHook"/>'s <c>speakUtterance:</c> replacement hands it to the
/// <see cref="ISpeechSynthesizerTarget"/>: retained by the hook until the target gives it back with
/// <see cref="ISpeechSynthesizerHook.ReleaseUtterance"/>.
/// </summary>
/// <param name="Value">The retained <c>AVSpeechUtterance</c>.</param>
internal sealed record SpeechUtteranceReference(nint Value) : Handle<nint>(Value);
