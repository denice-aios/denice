// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>
/// DENICE's own ALSA playback PCM as <see cref="IAlsaPcm.OpenPlayback"/> hands it out: the <c>snd_pcm_t*</c>, which its
/// holder passes back to <see cref="IAlsaPcm"/> without reading.
/// </summary>
/// <param name="Value">The <c>snd_pcm_t*</c>.</param>
internal sealed record AlsaPlayback(nint Value) : Handle<nint>(Value);
