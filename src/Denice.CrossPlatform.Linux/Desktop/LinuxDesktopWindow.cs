// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Failures;
using Denice.CrossPlatform.Linux.Browser;
using Denice.Desktop.Browser;
using Denice.Desktop.Frames;
using SkiaSharp;

namespace Denice.CrossPlatform.Linux.Desktop;

/// <summary>
/// The Linux desktop window: the X11 window with its EGL and GLES compositor, and the two owned copies of Chromium's
/// DMA-BUF frames (page and popup). Without a recording it draws the core's <see cref="SceneLayout"/> straight into the
/// window surface. While recording, CUDA reads only GLES textures, never the EGL window surface, so the same frame at the
/// same size is drawn into an owned texture that is presented 1:1 and read by the encoder; a frame of another size than the
/// encoder's, after a resize or an odd window dimension, is aspect-fitted into a texture of the recording size.
/// </summary>
internal sealed class LinuxDesktopWindow : IDesktopWindow
{
    private readonly LinuxGpuContext _graphics;
    private readonly LinuxSharedFrame _page;
    private readonly LinuxSharedFrame _popup;
    private LinuxOwnedTexture? _presentation;
    private LinuxOwnedTexture? _resizedFrame;
    private SKSizeI _recordingSize;
    private bool _disposed;

    private LinuxDesktopWindow(LinuxGpuContext graphics, LinuxSharedFrame page, LinuxSharedFrame popup)
    {
        _graphics = graphics;
        _page = page;
        _popup = popup;
    }

    /// <inheritdoc />
    public bool IsOpen => !_graphics.Window.CloseRequested;

    /// <inheritdoc />
    public SKSizeI PixelSize => _graphics.Window.Size;

    /// <inheritdoc />
    /// <remarks>X11 draws without a backing scale: a pixel is a point.</remarks>
    public SKSizeI PointSize => _graphics.Window.Size;

    /// <inheritdoc />
    public string Renderer => _graphics.Renderer;

    /// <inheritdoc />
    public bool ReleaseFailed => _graphics.CleanupFailed;

    /// <summary>Gets the compositor the encoder's CUDA context shares.</summary>
    internal LinuxGpuContext Graphics => _graphics;

    private bool IsRecording => !_recordingSize.IsEmpty;

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _graphics.BindForRelease();
        _resizedFrame?.Dispose();
        _presentation?.Dispose();
        _page.Dispose();
        _popup.Dispose();
        _graphics.Dispose();
    }

    /// <inheritdoc />
    public IDisposable BeginIteration() => NoIterationScope.Instance;

    /// <inheritdoc />
    public IDisposable UseGpu()
    {
        _graphics.MakeCurrent();
        return new GpuScope(_graphics.ReleaseCurrent);
    }

    /// <inheritdoc />
    public void PumpEvents(IPlatformBrowser browser)
    {
        _graphics.Window.AttachBrowser(browser);
        _graphics.Window.Pump();
    }

    /// <inheritdoc />
    public SKSurface CreateSurface(int width, int height)
    {
        _graphics.MakeCurrent();
        return _graphics.Egl.CreateSurface(width, height) ?? throw new InvalidOperationException("Skia could not allocate an offscreen GPU surface.");
    }

    /// <inheritdoc />
    public void ImportBrowserFrame(BrowserLayer layer, scoped in BrowserGpuBuffer buffer, int format, int width, int height) =>
        (layer == BrowserLayer.Popup ? _popup : _page).Copy(in buffer, format, width, height);

    /// <inheritdoc />
    public void Present(double seconds, in SceneLayout layout)
    {
        SKSizeI size = layout.PixelSize;
        if (!IsOpen)
        {
            return;
        }

        using SKSurface target = _graphics.CreateWindowTarget();
        if (!IsRecording)
        {
            Compose(target.Canvas, seconds, layout);
            target.Flush();
        }
        else
        {
            // Recording: the same frame at the same size, drawn into a texture CUDA can read and presented 1:1.
            LinuxOwnedTexture presentation = PresentationTexture(size);
            Compose(presentation.Surface.Canvas, seconds, layout);
            presentation.Surface.Flush();
            using (SKImage image = presentation.Surface.Snapshot())
            {
                target.Canvas.DrawImage(image, 0, 0, SKSamplingOptions.Default);
            }

            target.Flush();
        }

        _graphics.Present();
    }

    /// <inheritdoc />
    public void ShowStatus(string message) => _graphics.Window.ShowTitle(message);

    /// <summary>Opens the X11 window with its EGL context, renderer checks and DMA-BUF import; X11 startup errors are trapped.</summary>
    /// <param name="width">The initial window width.</param>
    /// <param name="height">The initial window height.</param>
    /// <param name="graphics">Records the X error handler's failures for the run loop.</param>
    /// <returns>The window.</returns>
    /// <remarks>X11 startup trapping is finished and restored before CefInitialize.</remarks>
    internal static LinuxDesktopWindow Create(int width, int height, ICallbackFailures graphics) =>
        Create(LinuxGpuContext.Create(width, height, graphics));

    /// <summary>Composes over the given GPU context, which the window then owns, with the DMA-BUF import on it.</summary>
    /// <param name="context">The window's EGL context.</param>
    /// <returns>The window.</returns>
    internal static LinuxDesktopWindow Create(LinuxGpuContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        LinuxSharedFrame? page = null;
        try
        {
            page = LinuxSharedFrame.Create(context);
            return new LinuxDesktopWindow(context, page, LinuxSharedFrame.Create(context));
        }
        catch
        {
            page?.Dispose();
            context.Dispose();
            throw;
        }
    }

    /// <summary>Starts drawing through the recorded texture, at the encoder's size; called when the encoder is created.</summary>
    /// <param name="size">The encoder's even pixel size.</param>
    internal void StartRecording(SKSizeI size) => _recordingSize = size;

    /// <summary>Captures the presented frame at the recording size, when the encoder takes a frame.</summary>
    /// <returns>The texture the encoder copies.</returns>
    internal LinuxOwnedTexture RecordedTexture() =>
        RecordingFrame(_presentation ?? throw new InvalidOperationException("No frame has been presented for recording."));

    /// <summary>Draws the orb in its slot, the page over the scene and a shown popup, mapped onto the canvas's pixel size.</summary>
    private void Compose(SKCanvas canvas, double seconds, in SceneLayout layout)
    {
        canvas.Clear(OrbScene.Ground);
        canvas.Save();
        layout.MapScene(canvas);
        layout.DrawOrb(canvas, seconds);
        if (layout.PageSource is { } page)
        {
            using SKImage image = _page.Surface.Snapshot();
            canvas.DrawImage(image, page, layout.SceneBounds, new SKSamplingOptions(SKFilterMode.Linear));
        }

        if (layout.PopupSource is { } popup)
        {
            using SKImage image = _popup.Surface.Snapshot();
            canvas.DrawImage(image, popup, layout.PopupDestination, new SKSamplingOptions(SKFilterMode.Linear));
        }

        canvas.Restore();
    }

    /// <summary>Returns the presentation texture at the window's current pixel size, replacing it after a resize.</summary>
    private LinuxOwnedTexture PresentationTexture(SKSizeI size)
    {
        if (_presentation is { } current && current.Width == size.Width && current.Height == size.Height)
        {
            return current;
        }

        // The recorder copies each frame synchronously, so no consumer still retains the previous texture.
        _presentation?.Dispose();
        _presentation = null;
        _presentation = LinuxOwnedTexture.Create(_graphics, size.Width, size.Height);
        return _presentation;
    }

    /// <summary>
    /// Returns the frame the encoder records: the presented texture itself at the recording size, or, after a resize or an
    /// odd window dimension, that frame aspect-fitted into a texture of the recording size.
    /// </summary>
    private LinuxOwnedTexture RecordingFrame(LinuxOwnedTexture presentation)
    {
        if (presentation.Width == _recordingSize.Width && presentation.Height == _recordingSize.Height)
        {
            return presentation;
        }

        _resizedFrame ??= LinuxOwnedTexture.Create(_graphics, _recordingSize.Width, _recordingSize.Height);
        SKCanvas canvas = _resizedFrame.Surface.Canvas;
        canvas.Clear(OrbScene.Ground);
        using (SKImage image = presentation.Surface.Snapshot())
        {
            canvas.DrawImage(image, OrbScene.AspectFit(presentation.Width, presentation.Height, _recordingSize.Width, _recordingSize.Height), new SKSamplingOptions(SKFilterMode.Linear));
        }

        _resizedFrame.Surface.Flush();
        return _resizedFrame;
    }
}
