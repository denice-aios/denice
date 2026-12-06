// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.MacOS.Native;

namespace Denice.CrossPlatform.MacOS.Hardware.Desktop;

/// <summary>
/// One picture the window owns, as plain state: a BGRA, eight bits per channel, GPU-private Metal texture on the window's
/// device that the import side renders into and the draw side reads. <see cref="IMetalWindow.CreatePicture"/> creates it
/// and <see cref="IMetalWindow.ReleasePicture"/> releases it.
/// </summary>
internal sealed class MetalPicture
{
    /// <summary>Initializes a new instance of the <see cref="MetalPicture"/> class.</summary>
    /// <param name="texture">The retained Metal texture.</param>
    /// <param name="handle">The same texture's reference, as Skia takes it.</param>
    /// <param name="width">The pixel width.</param>
    /// <param name="height">The pixel height.</param>
    internal MetalPicture(RetainedObject texture, nint handle, int width, int height)
    {
        Texture = texture;
        Handle = handle;
        Width = width;
        Height = height;
    }

    /// <summary>Gets the retained Metal texture.</summary>
    internal RetainedObject Texture { get; }

    /// <summary>Gets the texture's reference, as Skia takes it; valid until <see cref="Texture"/> is released.</summary>
    internal nint Handle { get; }

    /// <summary>Gets the pixel width.</summary>
    internal int Width { get; }

    /// <summary>Gets the pixel height.</summary>
    internal int Height { get; }
}
