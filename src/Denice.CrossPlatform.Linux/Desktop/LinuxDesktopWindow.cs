// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.Failures;
using Denice.CrossPlatform.Linux.Browser;
using Denice.CrossPlatform.Linux.Hardware.Desktop;
using Denice.Desktop.Browser;
using Denice.Desktop.Frames;
using SkiaSharp;

namespace Denice.CrossPlatform.Linux.Desktop;

/// <summary>
/// The Linux desktop window: the X11 window with its EGL and GLES compositor. Each thread has its own EGL context
/// (frame-ownership design, approved by Tim on 2026-12-05): the main thread imports Chromium's DMA-BUF frames into the
/// layers' pictures on the import context (<see cref="LinuxSharedFrame"/>) and waits for that copy only; the frames thread
/// keeps the window's context current from <see cref="BeginDrawing"/> to <see cref="EndDrawing"/>, draws the core's
/// <see cref="SceneLayout"/> with the pictures it names into a presentation texture at the layout's composition size, shows
/// it fitted into the window (1:1 when the scene follows the window) when the frame goes to the screen, and inserts a GL fence after each frame's work (<see cref="SignalFrame"/>). The frames thread polls those
/// fences in order without waiting and publishes the frames they finished, which <see cref="CompletedFrames"/> reads on any
/// thread. While recording, the presented frame is drawn (aspect-fitted when its size differs) into one recording texture
/// at the encoder's size, which CUDA copies on its stream.
/// </summary>
internal sealed class LinuxDesktopWindow : IDesktopWindow
{
    private readonly GpuTexture?[] _page = new GpuTexture?[LayerPictures.Count];
    private readonly GpuTexture?[] _popup = new GpuTexture?[LayerPictures.Count];
    private readonly Queue<FrameFence> _fences = new();
    private LinuxGpuContext? _graphics;
    private LinuxSharedFrame? _import;
    private LinuxOwnedTexture? _presentation;
    private LinuxOwnedTexture? _recording;
    private SKSizeI _recordingSize;
    private bool _drawing;
    private long _completed;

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

    /// <inheritdoc />
    /// <remarks>Published by the frames thread, the only thread that polls the frame fences.</remarks>
    public long CompletedFrames => Volatile.Read(ref _completed);

    /// <summary>Gets the compositor the encoder's CUDA context shares.</summary>
    internal LinuxGpuContext Graphics => _graphics ?? throw NotOpen();

    /// <summary>Gets a value indicating whether the import context is current with no surface, for the run's evidence.</summary>
    internal bool IsImportSurfaceless => Import.IsSurfaceless;

    /// <summary>Gets the texture the last frame was presented from, on the window's context.</summary>
    internal LinuxOwnedTexture Presented => _presentation ?? throw new InvalidOperationException("No frame has been presented.");

    private LinuxSharedFrame Import => _import ?? throw NotOpen();

    /// <inheritdoc />
    public void Dispose() => Close();

    /// <inheritdoc />
    public void Open(int width, int height, CallbackFailures graphics)
    {
        ArgumentNullException.ThrowIfNull(graphics);
        if (_graphics is not null)
        {
            throw new InvalidOperationException("The Linux desktop window is already open.");
        }

        // X11 startup trapping is finished and restored before CefInitialize. The window's context is current on this
        // thread until the import side takes its place here, which leaves it to the frames thread.
        LinuxGpuContext context = LinuxGpuContext.Create(width, height, graphics);
        try
        {
            _import = LinuxSharedFrame.Create(context);
        }
        catch
        {
            context.Dispose();
            throw;
        }

        _graphics = context;
        Volatile.Write(ref _completed, 0);
        ReleaseFailed = false;
    }

    /// <inheritdoc />
    /// <remarks>
    /// The pictures and the import side are released on the import context; then the window's context, which the frames
    /// thread released when it ended drawing, is made current here for the window's own objects and its teardown.
    /// </remarks>
    public void Close()
    {
        if (_graphics is null)
        {
            return;
        }

        try
        {
            ReleasePictures();
            _import?.Dispose();
            ReleaseFailed = _import?.CleanupFailed ?? false;
            _import = null;
            _graphics.BindForRelease();
            DeleteFences(ServiceLookup.Get<IEglGraphics>());
            _recording?.Dispose();
            _recording = null;
            _presentation?.Dispose();
            _presentation = null;
            _recordingSize = SKSizeI.Empty;
            _graphics.Dispose();
            ReleaseFailed |= _graphics.CleanupFailed;
        }
        finally
        {
            _graphics = null;
            _drawing = false;
        }
    }

    /// <inheritdoc />
    public IDisposable BeginIteration() => NoIterationScope.Instance;

    /// <inheritdoc />
    public void PumpEvents(SceneFit fit) => Graphics.Window.Pump(ServiceLookup.Get<IPlatformBrowser>(), fit);

    /// <inheritdoc />
    public void BeginDrawing()
    {
        Graphics.MakeCurrent();
        _drawing = true;
    }

    /// <inheritdoc />
    /// <remarks>The one GPU wait on the frames thread, at its end: every frame's fence passes, so every frame is published.</remarks>
    public void EndDrawing()
    {
        if (!_drawing || _graphics is not { } graphics)
        {
            return;
        }

        graphics.Egl.Finish();
        PollFences(graphics.Egl);
        graphics.ReleaseCurrent();
        _drawing = false;
    }

    /// <inheritdoc />
    public SKSurface CreateSurface(int width, int height) =>
        Graphics.Egl.CreateSurface(width, height) ?? throw new InvalidOperationException("Skia could not allocate an offscreen GPU surface.");

    /// <inheritdoc />
    public void ImportBrowserFrame(BrowserLayer layer, int picture, Handle frame, int format, int width, int height)
    {
        if (frame is null || !frame.TryValue<DmaBuffer>(out DmaBuffer? buffer))
        {
            throw new BrowserFrameException("A Linux native pixmap with one to four planes is required.");
        }

        GpuTexture target = Picture(layer == BrowserLayer.Popup ? _popup : _page, picture, width, height);
        Import.Copy(buffer, format, target);
    }

    /// <inheritdoc />
    public void Present(double seconds, in SceneLayout layout, bool toScreen)
    {
        PollFences(Graphics.Egl);
        LinuxOwnedTexture presentation = PresentationTexture(layout.PixelSize);
        Compose(presentation.Surface.Canvas, seconds, layout);
        presentation.Surface.Flush();
        if (!toScreen)
        {
            return;
        }

        // The target borrows the window framebuffer until the swap has shown it.
        using SKSurface target = Graphics.CreateWindowTarget();
        using (SKImage image = presentation.Surface.Snapshot())
        {
            OrbScene.DrawFitted(target.Canvas, image, layout.WindowSize.Width, layout.WindowSize.Height, new SKSamplingOptions(SKFilterMode.Linear));
        }

        target.Flush();
        Graphics.Present();
    }

    /// <inheritdoc />
    public void SignalFrame(long frame)
    {
        IEglGraphics egl = Graphics.Egl;
        nint fence = egl.FenceSync();
        if (fence == 0)
        {
            throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"GLES could not fence frame {frame}; GL error 0x{egl.GlError():X4}."));
        }

        // Submitted, so the fence can pass without anyone waiting on it.
        egl.Flush();
        _fences.Enqueue(new FrameFence(frame, fence));
        PollFences(egl);
    }

    /// <inheritdoc />
    public void ShowStatus(string message) => Graphics.Window.ShowTitle(message);

    /// <summary>Records at the encoder's size from the next captured frame on; called when the encoder starts.</summary>
    /// <param name="size">The encoder's even pixel size.</param>
    internal void StartRecording(SKSizeI size) => _recordingSize = size;

    /// <summary>
    /// Draws the last presented frame into the recording texture at the encoder's size, aspect-fitted when its size
    /// differs, on the frames thread, and submits it without waiting.
    /// </summary>
    /// <returns>The texture the encoder copies; one texture serves every capture of the recording.</returns>
    internal LinuxOwnedTexture RecordedTexture()
    {
        LinuxOwnedTexture presentation = Presented;
        LinuxOwnedTexture recording = RecordingTexture();
        using (SKImage image = presentation.Surface.Snapshot())
        {
            OrbScene.DrawFitted(recording.Surface.Canvas, image, recording.Width, recording.Height, new SKSamplingOptions(SKFilterMode.Linear));
        }

        recording.Surface.Flush();
        return recording;
    }

    private static InvalidOperationException NotOpen() => new("The Linux desktop window is not open.");

    /// <summary>Gets whether an owned texture exists at a size.</summary>
    private static bool IsSized(LinuxOwnedTexture? texture, SKSizeI size) => texture is not null && texture.Width == size.Width && texture.Height == size.Height;

    /// <summary>Draws a layer's picture through the window's context when the layout shows one; wrapping binds it again.</summary>
    private static void DrawPicture(SKCanvas canvas, GpuTexture?[] pictures, PictureSource? source, SKRect destination)
    {
        if (source is not { } shown || pictures[shown.Picture] is not { } picture)
        {
            return;
        }

        using SKImage image = ServiceLookup.Get<IEglGraphics>().WrapTexture(picture.Name, picture.Width, picture.Height)
            ?? throw new InvalidOperationException("Skia could not wrap a browser picture on the window's context.");
        canvas.DrawImage(image, shown.Visible, destination, new SKSamplingOptions(SKFilterMode.Linear));
    }

    /// <summary>
    /// Publishes the frames whose fences have passed, in order, polling each with a zero timeout on the frames thread; a
    /// fence still pending stops the poll.
    /// </summary>
    private void PollFences(IEglGraphics egl)
    {
        while (_fences.TryPeek(out FrameFence next))
        {
            GlSyncWait passed = egl.ClientWaitSync(next.Fence, false, 0);
            if (passed == GlSyncWait.TimeoutExpired)
            {
                return;
            }

            if (passed == GlSyncWait.WaitFailed)
            {
                throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"GLES could not poll frame {next.Frame}'s fence; GL error 0x{egl.GlError():X4}."));
            }

            egl.DeleteSync(next.Fence);
            _ = _fences.Dequeue();
            Volatile.Write(ref _completed, next.Frame + 1);
        }
    }

    /// <summary>Deletes the fences still queued, on the window's context, at close.</summary>
    private void DeleteFences(IEglGraphics egl)
    {
        while (_fences.TryDequeue(out FrameFence pending))
        {
            egl.DeleteSync(pending.Fence);
        }
    }

    /// <summary>Draws the orb in its slot, the page over the scene and a shown popup, mapped onto the canvas's pixel size.</summary>
    private void Compose(SKCanvas canvas, double seconds, in SceneLayout layout)
    {
        canvas.Clear(OrbScene.Ground);
        canvas.Save();
        layout.MapScene(canvas);
        layout.DrawOrb(canvas, seconds);
        DrawPicture(canvas, _page, layout.PageSource, layout.SceneBounds);
        DrawPicture(canvas, _popup, layout.PopupSource, layout.PopupDestination);
        canvas.Restore();
    }

    /// <summary>Returns the presentation texture at the composition's pixel size, replacing it when that size changes.</summary>
    private LinuxOwnedTexture PresentationTexture(SKSizeI size)
    {
        if (!IsSized(_presentation, size))
        {
            _presentation?.Dispose();
            _presentation = null;
            _presentation = LinuxOwnedTexture.Create(Graphics, size.Width, size.Height);
        }

        return _presentation!;
    }

    /// <summary>Returns the recording texture at the encoder's size, made on the first capture of a recording.</summary>
    private LinuxOwnedTexture RecordingTexture()
    {
        if (!IsSized(_recording, _recordingSize))
        {
            _recording?.Dispose();
            _recording = null;
            _recording = LinuxOwnedTexture.Create(Graphics, _recordingSize.Width, _recordingSize.Height);
        }

        return _recording!;
    }

    /// <summary>
    /// Returns a layer's picture at the frame's size on the main thread, which the core gave it: a picture of another size
    /// is deleted and made again on the import context, as no other thread uses it.
    /// </summary>
    private GpuTexture Picture(GpuTexture?[] pictures, int picture, int width, int height)
    {
        if (pictures[picture] is { } current && current.Width == width && current.Height == height)
        {
            return current;
        }

        GpuTexture made = Import.CreatePicture(width, height);
        if (pictures[picture] is { } replaced)
        {
            LinuxSharedFrame.DeletePicture(replaced);
        }

        pictures[picture] = made;
        return made;
    }

    /// <summary>Deletes every picture on the import context, current on the main thread.</summary>
    private void ReleasePictures()
    {
        foreach (GpuTexture?[] pictures in (GpuTexture?[][])[_page, _popup])
        {
            for (int picture = 0; picture < pictures.Length; picture++)
            {
                if (pictures[picture] is { } released)
                {
                    LinuxSharedFrame.DeletePicture(released);
                    pictures[picture] = null;
                }
            }
        }
    }

    /// <summary>A frame's GL fence, waiting to pass.</summary>
    /// <param name="Frame">The frame's slot.</param>
    /// <param name="Fence">The GL sync object inserted after the frame's work.</param>
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    private readonly record struct FrameFence(long Frame, nint Fence);
}
