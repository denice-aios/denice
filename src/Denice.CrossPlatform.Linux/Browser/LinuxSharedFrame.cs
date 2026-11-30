// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.CrossPlatform.Linux.Desktop;
using Denice.CrossPlatform.Linux.Hardware.Desktop;
using Denice.Desktop.Browser;
using SkiaSharp;

namespace Denice.CrossPlatform.Linux.Browser;

/// <summary>
/// Copies callback-borrowed DMA-BUF images into an owned Skia GPU surface. It keeps the required extensions, the copy and
/// the order that completes the borrowed read on every path (drain, abandon on a failed flush, then release the texture
/// and image) and reaches EGL, GLES and Skia's GPU context only through <see cref="IEglGraphics"/>.
/// </summary>
internal sealed class LinuxSharedFrame : IDisposable
{
    private readonly LinuxGpuContext _graphics;
    private SKSurface? _surface;

    private LinuxSharedFrame(LinuxGpuContext graphics)
    {
        _graphics = graphics;
    }

    /// <summary>Gets the owned image from the most recent successful copy.</summary>
    internal SKSurface Surface => _surface ?? throw new InvalidOperationException("No Linux browser frame has arrived.");

    /// <inheritdoc />
    public void Dispose()
    {
        _surface?.Dispose();
        _surface = null;
    }

    /// <summary>Creates the importer after requiring the EGL and GLES image extensions it uses.</summary>
    /// <param name="graphics">The borrowed graphics owner, which must outlive this importer.</param>
    /// <returns>The importer.</returns>
    internal static LinuxSharedFrame Create(LinuxGpuContext graphics)
    {
        ArgumentNullException.ThrowIfNull(graphics);
        graphics.RequireExtension("EGL_KHR_image_base");
        graphics.RequireGlExtension("GL_OES_EGL_image");
        graphics.RequireExtension("EGL_EXT_image_dma_buf_import");
        graphics.RequireExtension("EGL_EXT_image_dma_buf_import_modifiers");
        graphics.Egl.BindImageImport();
        return new LinuxSharedFrame(graphics);
    }

    /// <summary>Copies every plane and finishes the GPU source read before returning.</summary>
    /// <param name="buffer">The borrowed native pixmap.</param>
    /// <param name="format">The CEF color format.</param>
    /// <param name="width">The coded width.</param>
    /// <param name="height">The coded height.</param>
    internal void Copy(scoped in BrowserGpuBuffer buffer, int format, int width, int height)
    {
        int[] attributes = LinuxDmaBufAttributes.Create(in buffer, format, width, height);
        _graphics.MakeCurrent();
        IEglGraphics egl = _graphics.Egl;
        nint image = egl.CreateDmaBufImage(attributes);
        if (image == 0)
        {
            throw new InvalidOperationException("EGL rejected the CEF DMA-BUF format, planes or modifier.");
        }

        uint texture = 0;
        bool submitted = false;
        try
        {
            texture = egl.TextureFromImage(image);
            if (texture == 0 || egl.GlError() != 0)
            {
                throw new InvalidOperationException("GLES cannot sample this DMA-BUF as a two-dimensional texture.");
            }

            egl.ResetSkia();
            using SKImage source = egl.WrapTexture(texture, width, height)
                ?? throw new InvalidOperationException("Skia could not wrap the imported DMA-BUF texture.");
            EnsureSurface(egl, width, height);
            Surface.Canvas.Clear(SKColors.Transparent);
            submitted = true;
            Surface.Canvas.DrawImage(source, 0, 0, new SKSamplingOptions(SKFilterMode.Nearest));
            Surface.Flush();
            egl.FlushSkiaAndWait();
        }
        finally
        {
            // Even an exception after draw must complete the borrowed source read.
            // Finish is a synchronization boundary, not a CPU pixel readback.
            try
            {
                if (submitted)
                {
                    DrainBorrowedRead(egl);
                }
            }
            finally
            {
                if (texture != 0)
                {
                    egl.DeleteTexture(texture);
                }

                _ = egl.DestroyImage(image);
                if (!egl.IsSkiaAbandoned)
                {
                    egl.ResetSkia();
                }
            }
        }
    }

    private static void DrainBorrowedRead(IEglGraphics egl)
    {
        try
        {
            // Skia can retain DrawImage until flush. glFinish alone does not
            // submit that deferred work, including on the exceptional path.
            egl.FlushSkiaAndWait();
        }
        catch
        {
            // Discard any remaining deferred references after a failed flush.
            // This context is no longer usable by the desktop after this error.
            egl.AbandonSkia();
            throw;
        }
        finally
        {
            egl.Finish();
        }
    }

    private void EnsureSurface(IEglGraphics egl, int width, int height)
    {
        if (_surface is not null && _surface.Canvas.DeviceClipBounds.Width == width && _surface.Canvas.DeviceClipBounds.Height == height)
        {
            return;
        }

        SKSurface replacement = egl.CreateSurface(width, height)
            ?? throw new InvalidOperationException("Skia could not allocate the owned Linux browser frame.");
        _surface?.Dispose();
        _surface = replacement;
    }
}
