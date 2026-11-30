// Copyright (c) Denice.ai. All rights reserved.

using SkiaSharp;

namespace Denice.CrossPlatform.Windows.Hardware.Desktop;

/// <summary>
/// The owned <see cref="ISkiaGpu"/> adapter: the single owner of the Skia GLES interface and GPU context on ANGLE. It is
/// <c>internal</c> with a <c>private</c> constructor and handed out only as its interface.
/// </summary>
internal sealed class SkiaGpu : ISkiaGpu
{
    private const uint GlTexture2D = 0x0DE1;
    private const uint GlRgba8 = 0x8058;
    private readonly GRGlInterface _gl;
    private readonly GRContext _context;

    // Private constructor (Wall 1): only this class's own factory constructs it.
    private SkiaGpu(GRGlInterface gl, GRContext context)
    {
        _gl = gl;
        _context = context;
    }

    /// <inheritdoc />
    public string Backend => _context.Backend.ToString();

    /// <inheritdoc />
    public void Reset() => _context.ResetContext();

    /// <inheritdoc />
    public void Flush() => _context.Flush();

    /// <inheritdoc />
    public void FlushAndWait() => _context.Flush(true, true);

    /// <inheritdoc />
    public SKSurface? WrapFramebuffer(int width, int height) => Wrap(width, height, GRSurfaceOrigin.BottomLeft);

    /// <inheritdoc />
    public SKSurface? WrapTextureFramebuffer(int width, int height) => Wrap(width, height, GRSurfaceOrigin.TopLeft);

    /// <inheritdoc />
    public bool DrawTexture(uint texture, int width, int height, Action<SKImage> draw)
    {
        ArgumentNullException.ThrowIfNull(draw);
        using var backend = new GRBackendTexture(width, height, false, new GRGlTextureInfo(GlTexture2D, texture, GlRgba8));
        using SKImage pixels = SKImage.FromTexture(_context, backend, GRSurfaceOrigin.TopLeft, SKColorType.Rgba8888, SKAlphaType.Premul);
        if (pixels is null || pixels.Handle == 0)
        {
            return false;
        }

        draw(pixels);
        return true;
    }

    /// <inheritdoc />
    public SKSurface? CreateSurface(int width, int height) =>
        SKSurface.Create(_context, false, new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));

    /// <inheritdoc />
    public void Dispose()
    {
        _context.Dispose();
        _gl.Dispose();
    }

    /// <summary>Creates the Skia GPU context on ANGLE's current GLES context, resolving its entry points through ANGLE.</summary>
    /// <param name="angle">ANGLE's entry points, the owner of the GLES library.</param>
    /// <returns>The context, as its interface.</returns>
    /// <exception cref="InvalidOperationException">Skia could not create or validate the GLES interface or the GPU context.</exception>
    internal static ISkiaGpu Create(IAngle angle)
    {
        ArgumentNullException.ThrowIfNull(angle);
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

        return new SkiaGpu(gl, context);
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

    private SKSurface? Wrap(int width, int height, GRSurfaceOrigin origin)
    {
        using var target = new GRBackendRenderTarget(width, height, 0, 0, new GRGlFramebufferInfo(0, GlRgba8));
        return SKSurface.Create(_context, target, origin, SKColorType.Rgba8888);
    }
}
