// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Windows.Desktop;

/// <summary>
/// A Direct3D 11 texture bound as a GLES texture on the draw context (<see cref="WindowsGpuContext.BindTexture"/>): its EGL
/// image, its GLES texture name and its size. The thread the context is current on holds it and gives it back to
/// <see cref="WindowsGpuContext.ReleasePicture"/>.
/// </summary>
internal sealed class GlPicture
{
    /// <summary>Initializes a new instance of the <see cref="GlPicture"/> class.</summary>
    /// <param name="image">The EGL image of the texture.</param>
    /// <param name="texture">The GLES texture name bound to the image; zero when binding failed.</param>
    /// <param name="width">The pixel width.</param>
    /// <param name="height">The pixel height.</param>
    internal GlPicture(Handle image, uint texture, int width, int height)
    {
        Image = image;
        Texture = texture;
        Width = width;
        Height = height;
    }

    /// <summary>Gets the EGL image of the texture.</summary>
    internal Handle Image { get; }

    /// <summary>Gets the GLES texture name bound to the image; zero when binding failed.</summary>
    internal uint Texture { get; }

    /// <summary>Gets the pixel width.</summary>
    internal int Width { get; }

    /// <summary>Gets the pixel height.</summary>
    internal int Height { get; }
}
