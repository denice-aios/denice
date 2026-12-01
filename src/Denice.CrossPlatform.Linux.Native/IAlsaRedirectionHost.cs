// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>
/// The owner side of a browser engine's redirected <c>snd_pcm_*</c> calls: the replacement functions and the handles the
/// engine holds for redirected playback, which never reach libasound. A <see cref="IAlsaRedirectionTarget"/> reaches native
/// code only through it.
/// </summary>
internal interface IAlsaRedirectionHost
{
    /// <summary>Makes <paramref name="target"/> answer the redirected calls, once per process.</summary>
    /// <param name="target">The target.</param>
    /// <returns>The replacement function for each redirected name.</returns>
    /// <exception cref="InvalidOperationException">A target is already installed.</exception>
    IReadOnlyDictionary<string, nint> Redirect(IAlsaRedirectionTarget target);

    /// <summary>Allocates a handle the engine holds as its snd_pcm_t*; it is a token the engine never dereferences.</summary>
    /// <returns>The handle.</returns>
    nint NewHandle();

    /// <summary>Frees a handle from <see cref="NewHandle"/>.</summary>
    /// <param name="handle">The handle.</param>
    void FreeHandle(nint handle);
}
