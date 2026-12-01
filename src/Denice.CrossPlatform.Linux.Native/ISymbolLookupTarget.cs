// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>
/// What a redirected <c>dlsym</c> hands the patched image (<see cref="IImagePatcher.RedirectSymbolLookups"/>). The owner
/// translates the arguments and has already made the real lookup; this decides the answer with no pointers. It runs on the
/// image's own threads and must not throw.
/// </summary>
internal interface ISymbolLookupTarget
{
    /// <summary>Decides what one lookup returns.</summary>
    /// <param name="name">The looked-up name, or null.</param>
    /// <param name="real">The real dlsym result.</param>
    /// <returns>The function handed to the image.</returns>
    nint Resolve(string? name, nint real);
}
