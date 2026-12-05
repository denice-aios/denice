// Copyright (c) Denice.ai. All rights reserved.

using SkiaSharp;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The orb slot the GPU fixtures draw the orb in without a page to report one: centred, a side of 36% of the smaller
/// dimension, as the screen's None layout places it.
/// </summary>
internal static class CenteredOrbSlot
{
    /// <summary>Gets the centred slot in a scene of the given size.</summary>
    /// <param name="size">The scene's size.</param>
    /// <returns>The slot.</returns>
    internal static SKRect In(SKSizeI size)
    {
        float side = Math.Min(size.Width, size.Height) * 0.36f;
        return SKRect.Create((size.Width - side) / 2, (size.Height - side) / 2, side, side);
    }
}
