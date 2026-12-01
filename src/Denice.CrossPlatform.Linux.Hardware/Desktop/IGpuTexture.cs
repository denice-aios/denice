// Copyright (c) Denice.ai. All rights reserved.

using SkiaSharp;

namespace Denice.CrossPlatform.Linux.Hardware.Desktop;

/// <summary>
/// One owned RGBA8 GLES texture and the Skia render surface on it. Disposing releases the surface, its backend texture
/// description and the GLES texture; the owner completes GPU work and guards consumers before it does.
/// </summary>
internal interface IGpuTexture : IDisposable
{
    /// <summary>Gets the GLES texture name, zero when GLES generated none.</summary>
    uint Name { get; }

    /// <summary>Gets the Skia render surface, or <see langword="null"/> before a successful <see cref="Wrap"/>.</summary>
    SKSurface? Surface { get; }

    /// <summary>Wraps the texture as a Skia render surface (top-left origin).</summary>
    /// <returns>Whether Skia wrapped it.</returns>
    bool Wrap();
}
