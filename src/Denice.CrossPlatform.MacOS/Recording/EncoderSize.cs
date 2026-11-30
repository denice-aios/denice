// Copyright (c) Denice.ai. All rights reserved.

using SkiaSharp;

namespace Denice.CrossPlatform.Recording;

/// <summary>
/// The recording size every desktop's encoder is created with: the presented frame's pixel size, aligned up to the even
/// dimensions H.264 chroma requires. Authored once with the macOS library and compile-linked into the Windows and Linux ones.
/// </summary>
internal static class EncoderSize
{
    /// <summary>Aligns one pixel dimension up to an even encoder dimension of at least two.</summary>
    /// <param name="pixels">The presented pixels.</param>
    /// <returns>The encoder dimension.</returns>
    internal static int Even(int pixels)
    {
        int aligned = Math.Max(2, pixels);
        return aligned + (aligned & 1);
    }

    /// <summary>Aligns a presented pixel size up to even encoder dimensions.</summary>
    /// <param name="size">The presented pixel size.</param>
    /// <returns>The encoder size.</returns>
    internal static SKSizeI Even(SKSizeI size) => new(Even(size.Width), Even(size.Height));
}
