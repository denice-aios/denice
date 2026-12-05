// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.CrossPlatform.Failures;
using Denice.CrossPlatform.Linux.Browser;
using Denice.Desktop.Browser;
using Denice.Desktop.Frames;
using SkiaSharp;

namespace Denice.CrossPlatform.Linux.Desktop;

/// <summary>
/// The Linux desktop window: the X11 window with its EGL and GLES compositor, and the two owned copies of Chromium's
/// DMA-BUF frames (page and popup). Without a recording it draws the core's <see cref="SceneLayout"/> straight into the
/// window surface. While recording, CUDA reads only GLES textures, never the EGL window surface, so the frame is drawn at
/// the layout's composition size into an owned texture that the encoder reads and the window shows fitted (1:1 when the
/// scene follows the window); a frame of another size than the encoder's, after a resize or an odd window dimension, is
/// aspect-fitted into a texture of the recording size.
/// </summary>
internal sealed class LinuxDesktopWindow : IDesktopWindow
{
    private LinuxGpuContext? _graphics;
    private LinuxSharedFrame? _page;
    private LinuxSharedFrame? _popup;
    private LinuxOwnedTexture? _presentation;
    private LinuxOwnedTexture? _resizedFrame;
    private SKSizeI _recordingSize;

    /// <summary>Initializes a new instance of the <see cref="LinuxDesktopWindow"/> class, with nothing native yet; made
    /// only in <see cref="Registration.Register"/>. <see cref="Open"/> opens the window.</summary>
    internal LinuxDesktopWindow()
    {
    }

    /// <inheritdoc />
    public bool IsOpen => _graphics is { } graphics && !graphics.Window.CloseRequested;

    /// <inheritdoc />
    public SKSizeI PixelSize => Graphics.Window.Size;

    /// <inheritdoc />
    /// <remarks>X11 draws without a backing scale: a pixel is a point.</remarks>
    public SKSizeI PointSize => Graphics.Window.Size;

    /// <inheritdoc />
    public string Renderer => Graphics.Renderer;

    /// <inheritdoc />
    public bool ReleaseFailed { get; private set; }

    /// <summary>Gets the compositor the encoder's CUDA context shares.</summary>
    internal LinuxGpuContext Graphics => _graphics ?? throw new InvalidOperationException("The Linux desktop window is not open.");

    private bool IsRecording => !_recordingSize.IsEmpty;

    private LinuxSharedFrame Page => _page ?? throw new InvalidOperationException("The Linux desktop window is not open.");

    private LinuxSharedFrame Popup => _popup ?? throw new InvalidOperationException("The Linux desktop window is not open.");

    /// <inheritdoc />
    public void Dispose()
    {
        if (_graphics is null)
        {
            return;
        }

        try
        {
            _graphics.BindForRelease();
            _resizedFrame?.Dispose();
            _resizedFrame = null;
            _presentation?.Dispose();
            _presentation = null;
            _page?.Dispose();
            _page = null;
            _popup?.Dispose();
            _popup = null;
            _recordingSize = SKSizeI.Empty;
            _graphics.Dispose();
            ReleaseFailed = _graphics.CleanupFailed;
        }
        finally
        {
            _graphics = null;
        }
    }

    /// <inheritdoc />
    public void Open(int width, int height, CallbackFailures graphics, TimeSpan browserGpuCopyTimeout)
    {
        ArgumentNullException.ThrowIfNull(graphics);
        if (_graphics is not null)
        {
            throw new InvalidOperationException("The Linux desktop window is already open.");
        }

        // X11 startup trapping is finished and restored before CefInitialize.
        LinuxGpuContext context = LinuxGpuContext.Create(width, height, graphics);
        LinuxSharedFrame? page = null;
        try
        {
            page = LinuxSharedFrame.Create(context);
            _popup = LinuxSharedFrame.Create(context);
        }
        catch
        {
            page?.Dispose();
            context.Dispose();
            throw;
        }

        _page = page;
        _graphics = context;
        ReleaseFailed = false;
    }

    /// <inheritdoc />
    public void Close() => Dispose();

    /// <inheritdoc />
    public IDisposable BeginIteration() => NoIterationScope.Instance;

    /// <inheritdoc />
    public IDisposable UseGpu()
    {
        Graphics.MakeCurrent();
        return new GpuScope(Graphics.ReleaseCurrent);
    }

    /// <inheritdoc />
    public void PumpEvents(SceneFit fit)
    {
        Graphics.Window.Pump(ServiceLookup.Get<IPlatformBrowser>(), fit);
    }

    /// <inheritdoc />
    public SKSurface CreateSurface(int width, int height)
    {
        Graphics.MakeCurrent();
        return Graphics.Egl.CreateSurface(width, height) ?? throw new InvalidOperationException("Skia could not allocate an offscreen GPU surface.");
    }

    /// <inheritdoc />
    public void ImportBrowserFrame(BrowserLayer layer, scoped in BrowserGpuBuffer buffer, int format, int width, int height) =>
        (layer == BrowserLayer.Popup ? Popup : Page).Copy(in buffer, format, width, height);

    /// <inheritdoc />
    public void Present(double seconds, in SceneLayout layout)
    {
        SKSizeI size = layout.PixelSize;
        if (!IsOpen)
        {
            return;
        }

        using SKSurface target = Graphics.CreateWindowTarget();
        if (!IsRecording)
        {
            Compose(target.Canvas, seconds, layout);
            target.Flush();
        }
        else
        {
            // Recording: the frame at the composition's size, drawn into a texture CUDA can read and shown fitted.
            LinuxOwnedTexture presentation = PresentationTexture(size);
            Compose(presentation.Surface.Canvas, seconds, layout);
            presentation.Surface.Flush();
            using (SKImage image = presentation.Surface.Snapshot())
            {
                OrbScene.DrawFitted(target.Canvas, image, layout.WindowSize.Width, layout.WindowSize.Height, new SKSamplingOptions(SKFilterMode.Linear));
            }

            target.Flush();
        }

        Graphics.Present();
    }

    /// <inheritdoc />
    public void ShowStatus(string message) => Graphics.Window.ShowTitle(message);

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
            using SKImage image = Page.Surface.Snapshot();
            canvas.DrawImage(image, page, layout.SceneBounds, new SKSamplingOptions(SKFilterMode.Linear));
        }

        if (layout.PopupSource is { } popup)
        {
            using SKImage image = Popup.Surface.Snapshot();
            canvas.DrawImage(image, popup, layout.PopupDestination, new SKSamplingOptions(SKFilterMode.Linear));
        }

        canvas.Restore();
    }

    /// <summary>Returns the presentation texture at the composition's pixel size, replacing it when that size changes.</summary>
    private LinuxOwnedTexture PresentationTexture(SKSizeI size)
    {
        if (_presentation is { } current && current.Width == size.Width && current.Height == size.Height)
        {
            return current;
        }

        // The recorder copies each frame synchronously, so no consumer still retains the previous texture.
        _presentation?.Dispose();
        _presentation = null;
        _presentation = LinuxOwnedTexture.Create(Graphics, size.Width, size.Height);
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

        _resizedFrame ??= LinuxOwnedTexture.Create(Graphics, _recordingSize.Width, _recordingSize.Height);
        using (SKImage image = presentation.Surface.Snapshot())
        {
            OrbScene.DrawFitted(_resizedFrame.Surface.Canvas, image, _recordingSize.Width, _recordingSize.Height, new SKSamplingOptions(SKFilterMode.Linear));
        }

        _resizedFrame.Surface.Flush();
        return _resizedFrame;
    }
}
