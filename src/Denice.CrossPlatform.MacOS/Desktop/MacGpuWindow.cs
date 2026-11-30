// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.CrossPlatform.Desktop;
using Denice.CrossPlatform.MacOS.Hardware.Desktop;
using Denice.CrossPlatform.MacOS.Hardware.Recording;
using Denice.Desktop.Browser;
using Denice.Desktop.Recording;
using SkiaSharp;
using Xilium.CefGlue;

namespace Denice.CrossPlatform.MacOS.Desktop;

/// <summary>
/// Composes the orb scene, the Chromium page and its popup into the presented window and the recording. It decides the
/// sizes (the encoder-aligned drawable), the aspect fit, the popup placement, the mouse mapping and when to recreate the
/// presentation surface; every GPU, Metal and window call goes through <see cref="IMetalWindow"/>, so this logic runs
/// against a fake on any machine.
/// </summary>
internal sealed class MacGpuWindow : IDisposable
{
    /// <summary>The initial scene width in pixels.</summary>
    internal const int Width = OrbScene.Width;

    /// <summary>The initial scene height in pixels.</summary>
    internal const int Height = OrbScene.Height;

    private const string Title = "DENICE — Native GPU Prototype";
    private const string RecordingFailedTitle = "DENICE — Recording failed: ";

    private readonly IMetalWindow _gpu;
    private readonly SKSurface _scene;
    private readonly SKSurface _browser;
    private readonly SKSurface _popup;
    private readonly SKSurface _recording;
    private SKSurface? _presentation;
    private int _presentationWidth;
    private int _presentationHeight;
    private SKRect _popupRect;
    private bool _popupVisible;
    private bool _disposed;

    private MacGpuWindow(IMetalWindow gpu)
    {
        _gpu = gpu;
        _scene = gpu.CreateSurface(Width, Height);
        _browser = gpu.CreateSurface(Width, Height);
        _popup = gpu.CreateSurface(Width, Height);
        _browser.Canvas.Clear(SKColors.Transparent);
        _popup.Canvas.Clear(SKColors.Transparent);
        WindowGeometry geometry = gpu.Geometry;
        RecordingWidth = EncoderAlignedPixels(geometry.Width, geometry.BackingScale);
        RecordingHeight = EncoderAlignedPixels(geometry.Height, geometry.BackingScale);
        _recording = gpu.CreateSurface(RecordingWidth, RecordingHeight);
    }

    /// <summary>Gets the initial drawable pixel width, aligned to an even codec dimension.</summary>
    internal int RecordingWidth { get; }

    /// <summary>Gets the initial drawable pixel height, aligned to an even codec dimension.</summary>
    internal int RecordingHeight { get; }

    /// <summary>Gets a value indicating whether the window remains open.</summary>
    internal bool IsOpen => _gpu.IsVisible && !MacApplication.QuitRequested;

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _gpu.WaitForGpu();
        _presentation?.Dispose();
        _recording.Dispose();
        _popup.Dispose();
        _browser.Dispose();
        _scene.Dispose();
        _gpu.Dispose();
    }

    /// <summary>Opens the GPU window on screen.</summary>
    /// <returns>The window.</returns>
    internal static MacGpuWindow Create() => Create(MetalWindow.Create(Title, Width, Height));

    /// <summary>Composes over the given GPU window, which this window then owns.</summary>
    /// <param name="gpu">The GPU window.</param>
    /// <returns>The window.</returns>
    internal static MacGpuWindow Create(IMetalWindow gpu) => new(gpu ?? throw new ArgumentNullException(nameof(gpu)));

    /// <summary>Converts a size in points to the even pixel dimension the drawable and the H.264 encoder share.</summary>
    /// <param name="points">The size in points.</param>
    /// <param name="backingScale">The pixels per point.</param>
    /// <returns>The even pixel dimension.</returns>
    internal static int EncoderAlignedPixels(double points, double backingScale)
    {
        // H.264 chroma dimensions must be even; the drawable uses the same aligned size as recording.
        return EncoderSize.Even(checked((int)Math.Ceiling(points * backingScale)));
    }

    /// <summary>Gets the centered rectangle that fits an image into a target without changing its aspect ratio.</summary>
    /// <param name="imageWidth">The image width.</param>
    /// <param name="imageHeight">The image height.</param>
    /// <param name="width">The target width.</param>
    /// <param name="height">The target height.</param>
    /// <returns>The letterboxed or pillarboxed destination rectangle.</returns>
    internal static SKRect AspectFit(int imageWidth, int imageHeight, int width, int height)
    {
        float scale = Math.Min(width / (float)imageWidth, height / (float)imageHeight);
        return SKRect.Create((width - (imageWidth * scale)) / 2, (height - (imageHeight * scale)) / 2, imageWidth * scale, imageHeight * scale);
    }

    /// <summary>Records the popup's placement and visibility.</summary>
    /// <param name="visible">Whether the popup is visible.</param>
    /// <param name="x">The page-relative horizontal position.</param>
    /// <param name="y">The page-relative vertical position.</param>
    /// <param name="width">The pixel width.</param>
    /// <param name="height">The pixel height.</param>
    internal void Popup(bool visible, int x, int y, int width, int height)
    {
        _popupVisible = visible;
        _popupRect = SKRect.Create(x, y, width, height);
    }

    /// <summary>Copies a borrowed Chromium IOSurface into the page or popup layer.</summary>
    /// <param name="surface">The borrowed IOSurface pointer.</param>
    /// <param name="format">The Chromium color type.</param>
    /// <param name="width">The pixel width.</param>
    /// <param name="height">The pixel height.</param>
    /// <param name="visibleX">The source image horizontal offset.</param>
    /// <param name="visibleY">The source image vertical offset.</param>
    /// <param name="visibleWidth">The source visible pixel width.</param>
    /// <param name="visibleHeight">The source visible pixel height.</param>
    /// <param name="popup">Whether this image belongs to a popup.</param>
    internal void CopyBrowserSurface(nint surface, int format, int width, int height, int visibleX, int visibleY, int visibleWidth, int visibleHeight, bool popup)
    {
        if (surface == 0 || width <= 0 || height <= 0)
        {
            return;
        }

        SKColorType colorType = (CefColorType)format switch
        {
            CefColorType.Bgra8888 => SKColorType.Bgra8888,
            CefColorType.Rgba8888 => SKColorType.Rgba8888,
            _ => throw new InvalidOperationException($"Unsupported Chromium GPU color format {format}."),
        };
        SKSurface target = popup ? _popup : _browser;
        SKRect source = SKRect.Create(visibleX, visibleY, visibleWidth > 0 ? visibleWidth : width, visibleHeight > 0 ? visibleHeight : height);
        SKRect destination = popup ? SKRect.Create(0, 0, _popupRect.Width, _popupRect.Height) : SKRect.Create(Width, Height);

        // The borrowed IOSurface may be reused as soon as this callback returns; the GPU window waits for the copy.
        _gpu.DrawFromSharedSurface(surface, colorType, width, height, image =>
        {
            target.Canvas.Clear(SKColors.Transparent);
            target.Canvas.DrawImage(image, source, destination, SKSamplingOptions.Default);
            target.Flush();
        });
    }

    /// <summary>Composes the scene and presents it, aspect-fit into the window's current encoder-aligned drawable size.</summary>
    /// <param name="seconds">The animation elapsed time in seconds.</param>
    internal void Render(double seconds)
    {
        SKCanvas canvas = _scene.Canvas;
        canvas.Clear(new SKColor(5, 8, 18));
        _gpu.DrawOrb(canvas, seconds);
        using (SKImage image = _browser.Snapshot())
        {
            canvas.DrawImage(image, 0, 0, SKSamplingOptions.Default);
        }

        if (_popupVisible)
        {
            using SKImage image = _popup.Snapshot();
            canvas.DrawImage(image, SKRect.Create(0, 0, _popupRect.Width, _popupRect.Height), _popupRect, SKSamplingOptions.Default);
        }

        _scene.Flush();
        WindowGeometry geometry = _gpu.Geometry;
        int width = EncoderAlignedPixels(geometry.Width, geometry.BackingScale);
        int height = EncoderAlignedPixels(geometry.Height, geometry.BackingScale);
        _ = _gpu.Present(width, height, destination =>
        {
            SKSurface presentation = EnsurePresentationSurface(width, height);
            using (SKImage scene = _scene.Snapshot())
            {
                DrawAspectFit(presentation.Canvas, scene, width, height);
            }

            using SKImage presented = presentation.Snapshot();
            destination.DrawImage(presented, 0, 0, SKSamplingOptions.Default);
        });
    }

    /// <summary>Shows a recording failure in the window title.</summary>
    /// <param name="message">The recording error to display.</param>
    internal void ReportRecordingError(string message) => _gpu.SetTitle(RecordingFailedTitle + message);

    /// <summary>Reads the last presented frame, aspect-fit to the recording size, as BGRA pixels.</summary>
    /// <param name="destination">The BGRA pixel destination.</param>
    /// <param name="stride">The destination bytes per row.</param>
    internal void ReadFrame(nint destination, int stride)
    {
        SKImage presentation = SnapshotPresentation();
        using (presentation)
        {
            DrawAspectFit(_recording.Canvas, presentation, RecordingWidth, RecordingHeight);
        }

        if (!_recording.ReadPixels(new SKImageInfo(RecordingWidth, RecordingHeight, SKColorType.Bgra8888, SKAlphaType.Premul), destination, stride, 0, 0))
        {
            throw new IOException("Cannot read the composed GPU frame for recording.");
        }
    }

    /// <summary>Copies the last presented frame directly into the encoder's GPU-backed buffer.</summary>
    /// <param name="pixelBuffer">The encoder-owned buffer.</param>
    internal void CopyRecordingFrame(IPixelBuffer pixelBuffer)
    {
        ArgumentNullException.ThrowIfNull(pixelBuffer);
        using SKImage presentation = SnapshotPresentation();
        _gpu.DrawToSharedSurface(pixelBuffer.Surface, RecordingWidth, RecordingHeight, target => DrawAspectFit(target, presentation, RecordingWidth, RecordingHeight));
    }

    /// <summary>Maps a Cocoa mouse event in this window to the page's logical coordinates and forwards it to the browser.</summary>
    /// <param name="evt">The Cocoa input event.</param>
    /// <param name="browser">The browser receiving page input.</param>
    internal void HandleEvent(nint evt, IPlatformBrowser browser)
    {
        ArgumentNullException.ThrowIfNull(browser);
        int type = _gpu.EventType(evt);
        if (!_gpu.OwnsEvent(evt))
        {
            return;
        }

        switch (type)
        {
            case 1:
            case 2:
            case 3:
            case 4:
            case 25:
            case 26:
                SKPointI click = PageLocation(evt);
                browser.MouseClick(click.X, click.Y, type switch { 3 or 4 => 2, 25 or 26 => 1, _ => 0 }, type is 2 or 4 or 26, _gpu.ClickCount(evt));
                break;
            case 5:
            case 6:
            case 7:
            case 27:
                SKPointI move = PageLocation(evt);
                browser.MouseMove(move.X, move.Y, false);
                break;
        }
    }

    private static void DrawAspectFit(SKCanvas canvas, SKImage image, int width, int height)
    {
        canvas.Clear(SKColors.Black);
        canvas.DrawImage(image, AspectFit(image.Width, image.Height, width, height), SKSamplingOptions.Default);
    }

    private SKPointI PageLocation(nint evt)
    {
        WindowPoint point = _gpu.EventLocation(evt);
        WindowGeometry bounds = _gpu.Geometry;
        double scale = Math.Min(bounds.Width / Width, bounds.Height / Height);
        int x = (int)((point.X - ((bounds.Width - (Width * scale)) / 2)) / scale);
        int y = (int)(((bounds.Height - point.Y) - ((bounds.Height - (Height * scale)) / 2)) / scale);
        return new SKPointI(x, y);
    }

    private SKImage SnapshotPresentation() =>
        (_presentation ?? throw new IOException("No completed window frame is available for recording.")).Snapshot();

    private SKSurface EnsurePresentationSurface(int width, int height)
    {
        if (_presentation is not null && _presentationWidth == width && _presentationHeight == height)
        {
            return _presentation;
        }

        _presentation?.Dispose();
        _presentation = _gpu.CreateSurface(width, height);
        _presentationWidth = width;
        _presentationHeight = height;
        return _presentation;
    }
}
