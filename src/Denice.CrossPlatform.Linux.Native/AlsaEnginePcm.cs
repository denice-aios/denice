// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>
/// A browser engine's <c>snd_pcm_t*</c> as the redirection hands it to the <see cref="IAlsaRedirectionTarget"/>: made once
/// when the engine opens the pcm and kept until it closes it, equal for the same pcm, and written as its address in
/// hexadecimal, so the redirection's traces name the pcm as before.
/// </summary>
/// <param name="Value">The <c>snd_pcm_t*</c>: DENICE's own token for a playback pcm, the real one for a capture pcm.</param>
internal sealed record AlsaEnginePcm(nint Value) : Handle<nint>(Value)
{
    /// <inheritdoc />
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"0x{Value:x}");
}
