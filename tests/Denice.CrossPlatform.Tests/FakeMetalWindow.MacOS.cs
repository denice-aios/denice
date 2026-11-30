// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.CrossPlatform.MacOS.Desktop;
using Denice.CrossPlatform.MacOS.Hardware.Desktop;
using SkiaSharp;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// A GPU window with no GPU: CPU raster Skia surfaces stand in for the Metal ones, shared IOSurfaces are solid-color
/// images, and every call is recorded, so the desktop's composition logic runs on any machine.
/// </summary>
internal sealed class FakeMetalWindow : IMetalWindow
{
    private readonly Dictionary<nint, FakeCocoaEvent> _events = [];

    /// <inheritdoc />
    public bool IsVisible => VisibleWhen?.Invoke() ?? Visible;

    /// <inheritdoc />
    public WindowGeometry Geometry => CurrentGeometry;

    internal bool Visible { get; set; } = true;

    internal Func<bool>? VisibleWhen { get; set; }

    internal WindowGeometry CurrentGeometry { get; set; } = new(MacGpuWindow.Width, MacGpuWindow.Height, 1);

    internal bool HasDrawable { get; set; } = true;

    internal SKColor PageColor { get; set; } = SKColors.Red;

    internal SKColor PopupColor { get; set; } = SKColors.Lime;

    internal List<SKSizeI> CreatedSurfaces { get; } = [];

    internal List<SKSizeI> PresentedSizes { get; } = [];

    internal List<SharedRead> SharedReads { get; } = [];

    internal List<SharedWrite> SharedWrites { get; } = [];

    internal List<double> OrbTimes { get; } = [];

    internal List<string> Titles { get; } = [];

    internal SKBitmap? LastPresented { get; private set; }

    internal SKBitmap? LastSharedWrite { get; private set; }

    internal int GpuWaits { get; private set; }

    internal int Disposals { get; private set; }

    /// <inheritdoc />
    public SKSurface CreateSurface(int width, int height)
    {
        CreatedSurfaces.Add(new SKSizeI(width, height));
        return SKSurface.Create(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
    }

    /// <inheritdoc />
    public void DrawOrb(SKCanvas canvas, double seconds) => OrbTimes.Add(seconds);

    /// <inheritdoc />
    public void DrawFromSharedSurface(nint surface, SKColorType colorType, int width, int height, Action<SKImage> draw)
    {
        SharedReads.Add(new SharedRead(surface, colorType, width, height));
        using SKSurface source = SKSurface.Create(new SKImageInfo(width, height, colorType, SKAlphaType.Premul));
        source.Canvas.Clear(surface == FakeSurfaces.Popup ? PopupColor : PageColor);
        using SKImage image = source.Snapshot();
        draw(image);
    }

    /// <inheritdoc />
    public void DrawToSharedSurface(nint surface, int width, int height, Action<SKCanvas> draw)
    {
        SharedWrites.Add(new SharedWrite(surface, width, height));
        using SKSurface target = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        draw(target.Canvas);
        LastSharedWrite?.Dispose();
        LastSharedWrite = Capture(target, width, height);
    }

    /// <inheritdoc />
    public bool Present(int width, int height, Action<SKCanvas> draw)
    {
        if (!HasDrawable)
        {
            return false;
        }

        PresentedSizes.Add(new SKSizeI(width, height));
        using SKSurface drawable = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        draw(drawable.Canvas);
        LastPresented?.Dispose();
        LastPresented = Capture(drawable, width, height);
        return true;
    }

    /// <inheritdoc />
    public void WaitForGpu() => GpuWaits++;

    /// <inheritdoc />
    public void SetTitle(string title) => Titles.Add(title);

    /// <inheritdoc />
    public bool OwnsEvent(nint evt) => _events[evt].Own;

    /// <inheritdoc />
    public int EventType(nint evt) => _events[evt].Type;

    /// <inheritdoc />
    public WindowPoint EventLocation(nint evt) => new(_events[evt].X, _events[evt].Y);

    /// <inheritdoc />
    public int ClickCount(nint evt)
    {
        FakeCocoaEvent value = _events[evt];
        return value.Type is 1 or 2 or 3 or 4 or 25 or 26 ? value.Clicks : throw new InvalidOperationException("clickCount is only valid for mouse-button events.");
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Disposals++;
        LastPresented?.Dispose();
        LastSharedWrite?.Dispose();
    }

    /// <summary>Registers a fake Cocoa event.</summary>
    /// <param name="evt">The event's identity.</param>
    /// <param name="value">The event.</param>
    internal void AddEvent(nint evt, FakeCocoaEvent value) => _events[evt] = value;

    private static SKBitmap Capture(SKSurface surface, int width, int height)
    {
        var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        _ = surface.ReadPixels(bitmap.Info, bitmap.GetPixels(), bitmap.RowBytes, 0, 0);
        return bitmap;
    }

    /// <summary>One import of a shared IOSurface as an image.</summary>
    /// <param name="Surface">The IOSurface.</param>
    /// <param name="ColorType">Its pixel layout.</param>
    /// <param name="Width">Its width.</param>
    /// <param name="Height">Its height.</param>
    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct SharedRead(nint Surface, SKColorType ColorType, int Width, int Height);

    /// <summary>One render into a shared IOSurface.</summary>
    /// <param name="Surface">The IOSurface.</param>
    /// <param name="Width">Its width.</param>
    /// <param name="Height">Its height.</param>
    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct SharedWrite(nint Surface, int Width, int Height);
}
