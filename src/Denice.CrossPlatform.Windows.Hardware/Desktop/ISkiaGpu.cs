// Copyright (c) Denice.ai. All rights reserved.

using SkiaSharp;

namespace Denice.CrossPlatform.Windows.Hardware.Desktop;

/// <summary>
/// The Skia GPU context over ANGLE's current GLES context: the only way the compositor reaches Skia's GPU API (GRContext,
/// GRGlInterface, GRBackendRenderTarget, GRBackendTexture). It hands out CPU-API wrappers (surfaces, images) only, so the
/// compositor's logic runs against a fake on any machine. It is the behaviour half of a context: the context is a
/// <see cref="SkiaGpuState"/> its owner holds.
/// </summary>
internal interface ISkiaGpu
{
    /// <summary>Creates the Skia GPU context on ANGLE's current GLES context, resolving its entry points through ANGLE.</summary>
    /// <returns>The context, released by <see cref="Release"/>.</returns>
    /// <exception cref="InvalidOperationException">Skia could not create or validate the GLES interface or the GPU context.</exception>
    SkiaGpuState Create();

    /// <summary>Gets the Skia backend's name.</summary>
    /// <param name="skia">The context.</param>
    /// <returns>The name.</returns>
    string Backend(SkiaGpuState skia);

    /// <summary>Tells Skia that GLES state was changed outside it.</summary>
    /// <param name="skia">The context.</param>
    void Reset(SkiaGpuState skia);

    /// <summary>Submits pending GPU drawing.</summary>
    /// <param name="skia">The context.</param>
    void Flush(SkiaGpuState skia);

    /// <summary>Submits pending GPU drawing and waits until the GPU has completed it.</summary>
    /// <param name="skia">The context.</param>
    void FlushAndWait(SkiaGpuState skia);

    /// <summary>Wraps the current window surface's default framebuffer (RGBA8, origin at the bottom left) for drawing.</summary>
    /// <param name="skia">The context.</param>
    /// <param name="width">The pixel width.</param>
    /// <param name="height">The pixel height.</param>
    /// <returns>The caller-owned surface, or <see langword="null"/> when Skia could not wrap the framebuffer.</returns>
    SKSurface? WrapFramebuffer(SkiaGpuState skia, int width, int height);

    /// <summary>
    /// Wraps the current D3D11-texture pbuffer's default framebuffer (RGBA8, origin at the top left) for drawing: ANGLE
    /// stores GL row 0 of that pbuffer in D3D row 0, so its rows stay top-down for the texture's readers.
    /// </summary>
    /// <param name="skia">The context.</param>
    /// <param name="width">The pixel width.</param>
    /// <param name="height">The pixel height.</param>
    /// <returns>The caller-owned surface, or <see langword="null"/> when Skia could not wrap the framebuffer.</returns>
    SKSurface? WrapTextureFramebuffer(SkiaGpuState skia, int width, int height);

    /// <summary>Wraps an RGBA8 GLES texture (origin at the top left) as an image for the duration of <paramref name="draw"/>.</summary>
    /// <param name="skia">The context.</param>
    /// <param name="texture">The GLES texture name.</param>
    /// <param name="width">The pixel width.</param>
    /// <param name="height">The pixel height.</param>
    /// <param name="draw">Draws the wrapped image.</param>
    /// <returns><see langword="false"/>, without drawing, when Skia could not wrap the texture.</returns>
    bool DrawTexture(SkiaGpuState skia, uint texture, int width, int height, Action<SKImage> draw);

    /// <summary>Creates an offscreen RGBA premultiplied surface on the GPU context, such as the orb's particle sprite.</summary>
    /// <param name="skia">The context.</param>
    /// <param name="width">The pixel width.</param>
    /// <param name="height">The pixel height.</param>
    /// <returns>The caller-owned surface, or <see langword="null"/> when Skia could not allocate it.</returns>
    SKSurface? CreateSurface(SkiaGpuState skia, int width, int height);

    /// <summary>Releases the GPU context and its GLES interface.</summary>
    /// <param name="skia">The context.</param>
    void Release(SkiaGpuState skia);
}
