// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using SkiaSharp;

namespace Denice.CrossPlatform.Windows.Hardware.Desktop;

/// <summary>
/// The owned <see cref="ISkiaGpu"/> adapter: the single owner of the Skia GLES interface and GPU context on ANGLE. It holds
/// no state; each context is the caller's <see cref="SkiaGpuState"/>. It is made only in this assembly's
/// <see cref="Registration.Register"/> and handed out only as its interface.
/// </summary>
internal sealed class SkiaGpu : ISkiaGpu
{
    private const uint GlTexture2D = 0x0DE1;
    private const uint GlRgba8 = 0x8058;

    /// <summary>Initializes a new instance of the <see cref="SkiaGpu"/> class.</summary>
    internal SkiaGpu()
    {
    }

    /// <inheritdoc />
    public SkiaGpuState Create()
    {
        IAngle angle = ServiceLookup.Get<IAngle>();
        GRGlInterface gl = Require(GRGlInterface.CreateGles(angle.GetProcAddress), "the GLES interface");
        GRContext context;
        try
        {
            context = Require(GRContext.CreateGl(gl), "the GPU context");
        }
        catch
        {
            gl.Dispose();
            throw;
        }

        if (!gl.Validate())
        {
            context.Dispose();
            gl.Dispose();
            throw new InvalidOperationException("ANGLE did not provide a usable Skia GPU context.");
        }

        return new SkiaGpuState(gl, context);
    }

    /// <inheritdoc />
    public string Backend(SkiaGpuState skia)
    {
        ArgumentNullException.ThrowIfNull(skia);
        return skia.Context.Backend.ToString();
    }

    /// <inheritdoc />
    public void Reset(SkiaGpuState skia)
    {
        ArgumentNullException.ThrowIfNull(skia);
        skia.Context.ResetContext();
    }

    /// <inheritdoc />
    public void Flush(SkiaGpuState skia)
    {
        ArgumentNullException.ThrowIfNull(skia);
        skia.Context.Flush();
    }

    /// <inheritdoc />
    public void FlushAndWait(SkiaGpuState skia)
    {
        ArgumentNullException.ThrowIfNull(skia);
        skia.Context.Flush(true, true);
    }

    /// <inheritdoc />
    public SKSurface? WrapFramebuffer(SkiaGpuState skia, int width, int height) => Wrap(skia, width, height, GRSurfaceOrigin.BottomLeft);

    /// <inheritdoc />
    public SKSurface? WrapTextureFramebuffer(SkiaGpuState skia, int width, int height) => Wrap(skia, width, height, GRSurfaceOrigin.TopLeft);

    /// <inheritdoc />
    public bool DrawTexture(SkiaGpuState skia, uint texture, int width, int height, Action<SKImage> draw)
    {
        ArgumentNullException.ThrowIfNull(skia);
        ArgumentNullException.ThrowIfNull(draw);
        using var backend = new GRBackendTexture(width, height, false, new GRGlTextureInfo(GlTexture2D, texture, GlRgba8));
        using SKImage pixels = SKImage.FromTexture(skia.Context, backend, GRSurfaceOrigin.TopLeft, SKColorType.Rgba8888, SKAlphaType.Premul);
        if (pixels is null || pixels.Handle == 0)
        {
            return false;
        }

        draw(pixels);
        return true;
    }

    /// <inheritdoc />
    public SKSurface? CreateSurface(SkiaGpuState skia, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(skia);
        return SKSurface.Create(skia.Context, false, new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
    }

    /// <inheritdoc />
    public void Release(SkiaGpuState skia)
    {
        ArgumentNullException.ThrowIfNull(skia);
        skia.Context.Dispose();
        skia.Gl.Dispose();
    }

    private static T Require<T>(T? resource, string description)
        where T : SKObject
    {
        if (resource is null || resource.Handle == 0)
        {
            resource?.Dispose();
            throw new InvalidOperationException($"Skia could not create {description}.");
        }

        return resource;
    }

    private static SKSurface? Wrap(SkiaGpuState skia, int width, int height, GRSurfaceOrigin origin)
    {
        ArgumentNullException.ThrowIfNull(skia);
        using var target = new GRBackendRenderTarget(width, height, 0, 0, new GRGlFramebufferInfo(0, GlRgba8));
        return SKSurface.Create(skia.Context, target, origin, SKColorType.Rgba8888);
    }
}
