// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>
/// The owner side of a browser engine's redirected <c>snd_pcm_*</c> calls: the replacement functions, the originals the
/// patched slots held, and the fake pcm memory the engine holds for redirected playback, which never reaches libasound.
/// The PulseAudio owner's install (<see cref="IPulseRedirectionHost.Install"/>) hands it the image.
/// </summary>
internal interface IAlsaRedirectionHost
{
    /// <summary>Patches each snd_pcm_* slot the image has with this owner's replacement and keeps the original; once per process.</summary>
    /// <param name="image">The image's jump slots.</param>
    /// <param name="target">What answers the redirected calls.</param>
    /// <returns>The names patched.</returns>
    /// <exception cref="InvalidOperationException">A target is already installed.</exception>
    IReadOnlyCollection<string> Redirect(ElfJumpSlots image, IAlsaRedirectionTarget target);
}
