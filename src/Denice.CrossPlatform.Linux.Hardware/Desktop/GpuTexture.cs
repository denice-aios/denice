// Copyright (c) Denice.ai. All rights reserved.

using SkiaSharp;

namespace Denice.CrossPlatform.Linux.Hardware.Desktop;

/// <summary>
/// One owned GLES texture with immutable RGBA8 storage, its Skia backend texture and render surface. It is plain state,
/// not a service: the desktop holds several at once. The behaviour is the registered <see cref="IEglGraphics"/>'s:
/// <see cref="IEglGraphics.CreateTexture"/> allocates it, <see cref="IEglGraphics.WrapOwnedTexture"/> wraps it for
/// drawing and <see cref="IEglGraphics.DeleteOwnedTexture"/> releases the surface, its backend texture description and
/// the GLES texture; the owner completes GPU work and guards consumers before it does.
/// </summary>
internal sealed class GpuTexture
{
    /// <summary>Initializes a new instance of the <see cref="GpuTexture"/> class for a texture GLES generated.</summary>
    /// <param name="name">The GLES texture name, zero when GLES generated none.</param>
    /// <param name="width">The pixel width.</param>
    /// <param name="height">The pixel height.</param>
    internal GpuTexture(uint name, int width, int height)
    {
        Name = name;
        Width = width;
        Height = height;
    }

    /// <summary>Gets or sets the GLES texture name, zero when GLES generated none or the texture was deleted.</summary>
    internal uint Name { get; set; }

    /// <summary>Gets the pixel width.</summary>
    internal int Width { get; }

    /// <summary>Gets the pixel height.</summary>
    internal int Height { get; }

    /// <summary>Gets or sets the Skia render surface, or <see langword="null"/> before a successful wrap.</summary>
    internal SKSurface? Surface { get; set; }

    /// <summary>Gets or sets the Skia backend texture description of a wrapped texture.</summary>
    internal GRBackendTexture? Backend { get; set; }
}
