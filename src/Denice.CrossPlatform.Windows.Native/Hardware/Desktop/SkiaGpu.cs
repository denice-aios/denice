// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;
using SkiaSharp;

namespace Denice.CrossPlatform.Windows.Native.Hardware.Desktop;

/// <summary>
/// The owned <see cref="ISkiaGpu"/> adapter: the single owner of the Skia GLES interface and GPU context on ANGLE. It holds
/// no state; each context is the caller's <see cref="SkiaGpuState"/> (a <see cref="SkiaContext"/> handle). It is made only in this assembly's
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
    public Handle Create()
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

        return new SkiaContext(new SkiaGpuState(gl, context));
    }

    /// <inheritdoc />
    public string Backend(Handle skia)
    {
        SkiaGpuState state = OwnHandles.State<SkiaGpuState>(skia);
        return state.Context.Backend.ToString();
    }

    /// <inheritdoc />
    public void Reset(Handle skia)
    {
        SkiaGpuState state = OwnHandles.State<SkiaGpuState>(skia);
        state.Context.ResetContext();
    }

    /// <inheritdoc />
    public void Flush(Handle skia)
    {
        SkiaGpuState state = OwnHandles.State<SkiaGpuState>(skia);
        state.Context.Flush();
    }

    /// <inheritdoc />
    public void FlushAndWait(Handle skia)
    {
        SkiaGpuState state = OwnHandles.State<SkiaGpuState>(skia);
        state.Context.Flush(true, true);
    }

    /// <inheritdoc />
    public SKSurface? WrapFramebuffer(Handle skia, int width, int height) => Wrap(skia, width, height, GRSurfaceOrigin.BottomLeft);

    /// <inheritdoc />
    public SKSurface? WrapTextureFramebuffer(Handle skia, int width, int height) => Wrap(skia, width, height, GRSurfaceOrigin.TopLeft);

    /// <inheritdoc />
    public bool DrawTexture(Handle skia, uint texture, int width, int height, Action<SKImage> draw)
    {
        SkiaGpuState state = OwnHandles.State<SkiaGpuState>(skia);
        ArgumentNullException.ThrowIfNull(draw);
        using var backend = new GRBackendTexture(width, height, false, new GRGlTextureInfo(GlTexture2D, texture, GlRgba8));
        using SKImage pixels = SKImage.FromTexture(state.Context, backend, GRSurfaceOrigin.TopLeft, SKColorType.Rgba8888, SKAlphaType.Premul);
        if (pixels is null || pixels.Handle == 0)
        {
            return false;
        }

        draw(pixels);
        return true;
    }

    /// <inheritdoc />
    public SKSurface? CreateSurface(Handle skia, int width, int height)
    {
        SkiaGpuState state = OwnHandles.State<SkiaGpuState>(skia);
        return SKSurface.Create(state.Context, false, new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
    }

    /// <inheritdoc />
    public void Release(Handle skia)
    {
        SkiaGpuState state = OwnHandles.State<SkiaGpuState>(skia);
        state.Context.Dispose();
        state.Gl.Dispose();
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

    private static SKSurface? Wrap(Handle skia, int width, int height, GRSurfaceOrigin origin)
    {
        SkiaGpuState state = OwnHandles.State<SkiaGpuState>(skia);
        using var target = new GRBackendRenderTarget(width, height, 0, 0, new GRGlFramebufferInfo(0, GlRgba8));
        return SKSurface.Create(state.Context, target, origin, SKColorType.Rgba8888);
    }
}
