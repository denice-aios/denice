// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Linux.Native;

namespace Denice.CrossPlatform.Linux.Browser;

/// <summary>Chromium's redirected ALSA output (<see cref="AlsaRedirection"/>), one per process.</summary>
internal interface IAlsaRedirection : IAlsaRedirectionTarget
{
    /// <summary>Gets the DENICE playback handles open now.</summary>
    int OpenStreams { get; }

    /// <summary>Installs the target with the ALSA owner and patches libcef.so's snd_pcm_* slots that the owner replaces.</summary>
    /// <param name="cef">libcef.so's jump slots.</param>
    void Install(ElfJumpSlots cef);
}
