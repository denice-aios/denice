// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>
/// An <c>AVSpeechSynthesizer</c> as <see cref="ISpeechSynthesizerHook"/>'s replacements hand it to the
/// <see cref="ISpeechSynthesizerTarget"/>, which passes it back to the hook without reading.
/// </summary>
/// <param name="Value">The <c>AVSpeechSynthesizer</c>.</param>
internal sealed record SpeechSynthesizerReference(nint Value) : Handle<nint>(Value);
