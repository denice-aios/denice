// Copyright (c) Denice.ai. All rights reserved.

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.Linux.Desktop;
using Denice.CrossPlatform.Linux.Native.Hardware.Desktop;
using Denice.Desktop.Browser;
using Denice.Desktop.Settings;
using Xilium.CefGlue;

namespace Denice.CrossPlatform.Linux.Browser;

/// <summary>
/// The Linux desktop's import side (frame-ownership design, approved by Tim on 2026-12-05): a second EGL context in the
/// window context's share group, current on the desktop's main thread for as long as the window is open (with no surface
/// where the display has EGL_KHR_surfaceless_context, otherwise on a 1x1 pbuffer), with a Skia context of its own. It makes
/// and frees the layers' pictures, and copies each callback-borrowed DMA-BUF image into one with a Skia draw, then waits
/// for that copy's GL fence only: the window's context, current on the frames thread, is never touched. It keeps the
/// required extensions, the surface choice, the copy's completion on every path and the teardown order, and reaches EGL,
/// GLES and Skia only through <see cref="IEglGraphics"/>.
/// </summary>
internal sealed class LinuxSharedFrame : IDisposable
{
    /// <summary>The EGL extension that lets the import context be current with no surface.</summary>
    internal const string SurfacelessExtension = "EGL_KHR_surfaceless_context";

    private Handle? _import;
    private bool _pbuffer;

    private LinuxSharedFrame(bool surfaceless)
    {
        IsSurfaceless = surfaceless;
    }

    /// <summary>Gets a value indicating whether the import context is current with no surface, rather than on a 1x1 pbuffer.</summary>
    internal bool IsSurfaceless { get; }

    /// <summary>Gets a value indicating whether releasing the import context reported an error.</summary>
    internal bool CleanupFailed { get; private set; }

    private Handle Import => _import ?? throw new ObjectDisposedException(nameof(LinuxSharedFrame));

    /// <summary>
    /// Releases the import side on the main thread, after its pictures were deleted: its Skia context, the context from
    /// this thread, its pbuffer and the context. A failed step is a cleanup failure; disposing again does nothing.
    /// </summary>
    public void Dispose()
    {
        if (_import is not { } import)
        {
            return;
        }

        IEglGraphics egl = ServiceLookup.Get<IEglGraphics>();
        egl.ReleaseImportSkia(import);
        CleanupFailed |= !egl.ReleaseCurrent();
        if (_pbuffer)
        {
            CleanupFailed |= !egl.DestroyImportPbuffer(import);
            _pbuffer = false;
        }

        CleanupFailed |= !egl.DestroyImportContext(import);
        _import = null;
    }

    /// <summary>
    /// Opens the import side on the calling thread, the main thread, after requiring the EGL and GLES image extensions it
    /// uses: the window context, current here since the window opened, is released for the frames thread, and the import
    /// context is made current here in its place.
    /// </summary>
    /// <param name="graphics">The window's GPU context, current on the calling thread.</param>
    /// <returns>The import side.</returns>
    internal static LinuxSharedFrame Create(LinuxGpuContext graphics)
    {
        ArgumentNullException.ThrowIfNull(graphics);
        graphics.RequireExtension("EGL_KHR_image_base");
        graphics.RequireGlExtension("GL_OES_EGL_image");
        graphics.RequireExtension("EGL_EXT_image_dma_buf_import");
        graphics.RequireExtension("EGL_EXT_image_dma_buf_import_modifiers");
        graphics.Egl.BindImageImport();
        graphics.ReleaseCurrent();
        var importer = new LinuxSharedFrame(LinuxGpuContext.HasExtension(graphics.Extensions, SurfacelessExtension));
        try
        {
            importer.Open();
        }
        catch
        {
            importer.Dispose();
            throw;
        }

        return importer;
    }

    /// <summary>Deletes a picture <see cref="CreatePicture"/> made, on the import context.</summary>
    /// <param name="picture">The picture.</param>
    internal static void DeletePicture(GpuTexture picture) => ServiceLookup.Get<IEglGraphics>().DeleteOwnedTexture(picture);

    /// <summary>Makes a picture on the import context: an RGBA8 texture in the share group, wrapped for the import side's Skia.</summary>
    /// <param name="width">The pixel width.</param>
    /// <param name="height">The pixel height.</param>
    /// <returns>The picture, deleted with <see cref="DeletePicture"/> on this thread.</returns>
    internal GpuTexture CreatePicture(int width, int height)
    {
        IEglGraphics egl = ServiceLookup.Get<IEglGraphics>();
        GpuTexture picture = egl.CreateTexture(width, height);
        uint error = egl.GlError();
        if (picture.Name == 0 || error != 0 || !egl.WrapImportTexture(Import, picture))
        {
            egl.DeleteOwnedTexture(picture);
            throw new BrowserFrameException(string.Create(CultureInfo.InvariantCulture, $"The import context could not make a {width}x{height} picture; GL error 0x{error:X4}."));
        }

        return picture;
    }

    /// <summary>
    /// Copies a borrowed DMA-BUF image into a picture and waits for that copy's fence only, at most the browser's GPU copy
    /// timeout (setting browser.gpuCopyTimeoutSeconds, read at each copy); when the fence did not pass, the import
    /// context's work is finished before the failure is reported, so the borrowed buffer is never read after the callback
    /// returns.
    /// </summary>
    /// <param name="buffer">The borrowed native pixmap.</param>
    /// <param name="format">The CEF color format.</param>
    /// <param name="picture">The picture, at the frame's size.</param>
    /// <exception cref="BrowserFrameException">EGL rejected the image, GLES could not sample it, or the copy did not complete.</exception>
    internal void Copy(DmaBuffer buffer, CefColorType format, GpuTexture picture)
    {
        ArgumentNullException.ThrowIfNull(picture);
        TimeSpan timeout = ServiceLookup.Get<ISettings>().Read(BrowserSettings.GpuCopyTimeout);
        int[] attributes = LinuxDmaBufAttributes.Create(buffer, format, picture.Width, picture.Height);
        IEglGraphics egl = ServiceLookup.Get<IEglGraphics>();
        Handle? image = egl.CreateDmaBufImage(attributes);
        if (image is null)
        {
            throw new BrowserFrameException("EGL rejected the CEF DMA-BUF format, planes or modifier.");
        }

        uint texture = 0;
        try
        {
            texture = egl.TextureFromImage(image);
            if (texture == 0 || egl.GlError() != 0)
            {
                throw new BrowserFrameException("GLES cannot sample this DMA-BUF as a two-dimensional texture.");
            }

            GlSyncWait copied = egl.CopyToTexture(Import, texture, picture, checked((ulong)timeout.Ticks * 100));
            if (copied is not (GlSyncWait.AlreadySignaled or GlSyncWait.ConditionSatisfied))
            {
                // The borrowed buffer may be reused once the callback returns: the copy's read completes first.
                egl.Finish();
                throw new BrowserFrameException(string.Create(CultureInfo.InvariantCulture, $"The DMA-BUF copy into the picture did not complete within {timeout.TotalSeconds:0.###} s (browser.gpuCopyTimeoutSeconds): {copied}."));
            }
        }
        finally
        {
            if (texture != 0)
            {
                egl.DeleteTexture(texture);
            }

            _ = egl.DestroyImage(image);
        }
    }

    private static void Require([DoesNotReturnIf(false)] bool success, string operation)
    {
        if (!success)
        {
            throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"EGL could not {operation}; error 0x{ServiceLookup.Get<IEglGraphics>().LastError:X4}."));
        }
    }

    private void Open()
    {
        IEglGraphics egl = ServiceLookup.Get<IEglGraphics>();
        Handle? import = egl.CreateImportContext();
        _import = import;
        Require(import is not null, "create the import context in the window context's share group");
        if (!IsSurfaceless)
        {
            _pbuffer = egl.CreateImportPbuffer(import);
            Require(_pbuffer, "create the import context's 1x1 pbuffer");
        }

        Require(egl.MakeImportCurrent(import), "make the import context current on the main thread");
        switch (egl.CreateImportSkia(import))
        {
            case SkiaCreation.IncompleteInterface:
                throw new InvalidOperationException("The GLES interface is incomplete for the import side's Skia.");
            case SkiaCreation.NoContext:
                throw new InvalidOperationException("Skia could not create the import side's GPU context.");
            default:
                break;
        }
    }
}
