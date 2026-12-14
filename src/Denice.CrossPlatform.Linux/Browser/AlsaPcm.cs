// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Linux.Browser;

/// <summary>
/// An ALSA stream as the audio trace names it: Chromium's <c>snd_pcm_t*</c>, which the shared trace passes on without
/// reading. Two for the same pointer are equal, so a trace groups every call on one stream.
/// </summary>
/// <param name="Value">The <c>snd_pcm_t*</c>.</param>
internal sealed record AlsaPcm(nint Value) : Handle<nint>(Value);
