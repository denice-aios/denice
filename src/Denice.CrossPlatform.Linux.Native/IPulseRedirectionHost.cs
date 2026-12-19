// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>
/// Redirects a loaded browser engine's audio output. The engine's dlsym slot is patched, so its lookups of the redirected
/// libpulse names return the PulseAudio owner's replacements, answered by the <see cref="IPulseRedirectionTarget"/>; its
/// snd_pcm_* slots are patched, so its ALSA playback opens get DENICE pcms, answered by the
/// <see cref="IAlsaRedirectionTarget"/>. The owners keep every pointer: the real functions, the engine's callbacks, the
/// mainloop APIs and time events, the buffers and operations they hand out, the originals and the fake pcm memory. A
/// stream or pcm the targets do not take over goes to the real library.
/// </summary>
public interface IPulseRedirectionHost
{
    /// <summary>Patches the image's dlsym slot and its snd_pcm_* slots, once per process.</summary>
    /// <param name="imageSuffix">The loaded image's path suffix, such as "/libcef.so".</param>
    /// <param name="pulse">What answers the redirected libpulse calls.</param>
    /// <param name="alsa">What answers the redirected ALSA playback calls.</param>
    /// <param name="pacing">How often, and how many times per tick, a taken PulseAudio stream's write requests are offered.</param>
    /// <returns>What was patched, for the trace.</returns>
    /// <exception cref="InvalidOperationException">The redirection is already installed, no loaded image ends with the suffix, or it has no dlsym slot.</exception>
    PatchedImage Install(string imageSuffix, IPulseRedirectionTarget pulse, IAlsaRedirectionTarget alsa, PulseRequestPacing pacing);
}
