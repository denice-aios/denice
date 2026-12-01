// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.CrossPlatform.Windows.Hardware.Desktop;
using SkiaSharp;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// A Skia GPU context with no GPU: framebuffers and wrapped textures are CPU raster surfaces and images, and every reset,
/// flush and wrap is counted or recorded.
/// </summary>
internal sealed class FakeSkiaGpu : ISkiaGpu
{
    /// <inheritdoc />
    public string Backend => "Fake";

    /// <summary>Gets or sets a value indicating whether wrapping a framebuffer fails.</summary>
    internal bool FramebufferFails { get; set; }

    /// <summary>Gets or sets a value indicating whether wrapping a texture fails.</summary>
    internal bool TextureFails { get; set; }

    /// <summary>Gets the number of resets.</summary>
    internal int Resets { get; private set; }

    /// <summary>Gets the number of flushes without a wait.</summary>
    internal int Flushes { get; private set; }

    /// <summary>Gets the number of flushes that waited for the GPU.</summary>
    internal int FlushesAndWaits { get; private set; }

    /// <summary>Gets the framebuffer sizes wrapped.</summary>
    internal List<SKSizeI> Framebuffers { get; } = [];

    /// <summary>Gets the offscreen surface sizes created.</summary>
    internal List<SKSizeI> Surfaces { get; } = [];

    /// <summary>Gets the textures wrapped for drawing.</summary>
    internal List<DrawnTexture> Textures { get; } = [];

    /// <summary>Gets a value indicating whether the context was released.</summary>
    internal bool IsDisposed { get; private set; }

    /// <inheritdoc />
    public void Reset() => Resets++;

    /// <inheritdoc />
    public void Flush() => Flushes++;

    /// <inheritdoc />
    public void FlushAndWait() => FlushesAndWaits++;

    /// <inheritdoc />
    public SKSurface? WrapFramebuffer(int width, int height)
    {
        Framebuffers.Add(new SKSizeI(width, height));
        return FramebufferFails ? null : SKSurface.Create(new SKImageInfo(width, height));
    }

    /// <inheritdoc />
    public SKSurface? WrapTextureFramebuffer(int width, int height) => WrapFramebuffer(width, height);

    /// <inheritdoc />
    public bool DrawTexture(uint texture, int width, int height, Action<SKImage> draw)
    {
        ArgumentNullException.ThrowIfNull(draw);
        Textures.Add(new DrawnTexture(texture, width, height));
        if (TextureFails)
        {
            return false;
        }

        using SKSurface pixels = SKSurface.Create(new SKImageInfo(width, height));
        using SKImage image = pixels.Snapshot();
        draw(image);
        return true;
    }

    /// <inheritdoc />
    public SKSurface? CreateSurface(int width, int height)
    {
        Surfaces.Add(new SKSizeI(width, height));
        return SKSurface.Create(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
    }

    /// <inheritdoc />
    public void Dispose() => IsDisposed = true;

    /// <summary>One texture wrapped for drawing.</summary>
    /// <param name="Name">The GLES texture name.</param>
    /// <param name="Width">The pixel width.</param>
    /// <param name="Height">The pixel height.</param>
    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct DrawnTexture(uint Name, int Width, int Height);
}
