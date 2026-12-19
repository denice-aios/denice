// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.Failures;
using Denice.CrossPlatform.MacOS.Desktop;
using Denice.CrossPlatform.MacOS.Native;
using Denice.CrossPlatform.MacOS.Native.Hardware.Desktop;
using Denice.CrossPlatform.MacOS.Native.Hardware.Recording;
using Denice.TestHelpers;
using SkiaSharp;
using Xilium.CefGlue;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// A GPU window with no GPU: CPU raster Skia surfaces stand in for the Metal ones, shared IOSurfaces are solid-color
/// images, and every call is recorded, so the desktop's composition logic runs on any machine.
/// </summary>
internal sealed class FakeMetalWindow : IMetalWindow, IDisposable
{
    private readonly Dictionary<nint, FakeCocoaEvent> _events = [];
    private readonly Dictionary<MetalPicture, SKSurface> _pictures = [];
    private readonly Dictionary<Handle, ulong> _signals = [];

    internal bool Visible { get; set; } = true;

    internal Func<bool>? VisibleWhen { get; set; }

    internal WindowGeometry CurrentGeometry { get; set; } = new(MacGpuWindow.Width, MacGpuWindow.Height, 1);

    internal bool HasDrawable { get; set; } = true;

    internal SKColor PageColor { get; set; } = SKColors.Red;

    internal SKColor PopupColor { get; set; } = SKColors.Lime;

    internal List<SKSizeI> CreatedSurfaces { get; } = [];

    /// <summary>Gets the windows whose draw context each surface was made on, in order.</summary>
    internal List<Handle> SurfaceWindows { get; } = [];

    /// <summary>Gets the windows this fake opened, in order.</summary>
    internal List<Handle> Opened { get; } = [];

    internal List<SKSizeI> PresentedSizes { get; } = [];

    internal List<SharedRead> SharedReads { get; } = [];

    internal List<SharedWrite> SharedWrites { get; } = [];

    internal List<string> Titles { get; } = [];

    internal SKBitmap? LastPresented { get; private set; }

    internal SKBitmap? LastSharedWrite { get; private set; }

    internal int GpuWaits { get; private set; }

    internal int ImportsOpened { get; private set; }

    internal int ImportsClosed { get; private set; }

    internal List<SKSizeI> CreatedPictures { get; } = [];

    internal int PicturesReleased { get; private set; }

    internal int PictureDraws { get; private set; }

    internal int PictureWraps { get; private set; }

    internal List<ulong> SignalsSent { get; } = [];

    internal int Closes { get; private set; }

    /// <summary>Gets or sets a value indicating whether the fake GPU holds back its signals, as if still working.</summary>
    internal bool HoldGpu { get; set; }

    public Handle Open(string title, int width, int height)
    {
        // No Metal device, queue, context, window or layer: the desktop window only hands the state back to this fake.
        Handle window = new OpenMetalWindow(new MetalWindowState(Empty(), Empty(), null!, Empty(), Empty()));
        Opened.Add(window);
        return window;
    }

    public void Close(Handle window)
    {
        Closes++;
        ((OpenMetalWindow)window).Value.IsClosed = true;
    }

    public bool IsVisible(Handle window) => VisibleWhen?.Invoke() ?? Visible;

    public WindowGeometry Geometry(Handle window) => CurrentGeometry;

    public SKSurface CreateSurface(Handle window, int width, int height)
    {
        CreatedSurfaces.Add(new SKSizeI(width, height));
        SurfaceWindows.Add(window);
        return SKSurface.Create(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
    }

    /// <inheritdoc />
    public Handle BorrowFrame(CefAcceleratedPaintInfo info) => BorrowedSurface.From(info);

    /// <inheritdoc />
    public void CopyToPicture(Handle window, Handle import, Handle surface, SKColorType colorType, MetalPicture picture)
    {
        nint borrowed = OwnHandles.Pointer<BorrowedSurface>(surface);
        SharedReads.Add(new SharedRead(borrowed, colorType, picture.Width, picture.Height));
        _pictures[picture].Canvas.Clear(borrowed == FakeSurfaces.Popup ? PopupColor : PageColor);
    }

    /// <inheritdoc />
    public void DrawToSharedSurface(Handle window, PixelBufferState buffer, int width, int height, Action<SKCanvas> draw)
    {
        // The IOSurface is read as the real window reads it: through the pixel buffer service, inside the native library.
        nint surface = ServiceLookup.Get<IPixelBuffer>().Surface(buffer);
        SharedWrites.Add(new SharedWrite(surface, width, height));
        using SKSurface target = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        draw(target.Canvas);
        LastSharedWrite?.Dispose();
        LastSharedWrite = Capture(target, width, height);
    }

    /// <inheritdoc />
    public bool Present(Handle window, int width, int height, Action<SKCanvas> draw)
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
    public Handle OpenImport(Handle window)
    {
        ImportsOpened++;

        // No queue or Skia context: pictures are CPU raster surfaces this fake keeps.
        return new MetalImport(new MetalImportState(Empty(), null!));
    }

    /// <inheritdoc />
    public void CloseImport(Handle import)
    {
        MetalImportState state = ((MetalImport)import).Value;
        if (!state.IsClosed)
        {
            ImportsClosed++;
            state.IsClosed = true;
        }
    }

    /// <inheritdoc />
    public MetalPicture CreatePicture(Handle window, int width, int height)
    {
        CreatedPictures.Add(new SKSizeI(width, height));
        var picture = new MetalPicture(Empty(), 0, width, height);
        _pictures[picture] = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        return picture;
    }

    /// <inheritdoc />
    public void ReleasePicture(MetalPicture picture)
    {
        PicturesReleased++;
        if (_pictures.Remove(picture, out SKSurface? surface))
        {
            surface.Dispose();
        }
    }

    /// <inheritdoc />
    public void DrawToPicture(Handle import, MetalPicture picture, Action<SKCanvas> draw)
    {
        PictureDraws++;
        draw(_pictures[picture].Canvas);
    }

    /// <inheritdoc />
    public SKImage WrapPicture(Handle window, MetalPicture picture)
    {
        PictureWraps++;
        return _pictures[picture].Snapshot();
    }

    /// <inheritdoc />
    public Handle CreateSignal(Handle window)
    {
        Handle signal = new MetalSignal(new MetalSignalState(Empty()));
        _signals[signal] = 0;
        return signal;
    }

    /// <inheritdoc />
    public void ReleaseSignal(Handle signal) => _signals.Remove(signal);

    /// <inheritdoc />
    public void Signal(Handle window, Handle signal, ulong value)
    {
        // The fake GPU finishes its work at once unless the test holds it back.
        SignalsSent.Add(value);
        if (!HoldGpu)
        {
            _signals[signal] = value;
        }
    }

    /// <inheritdoc />
    public ulong SignaledValue(Handle signal) => _signals[signal];

    /// <inheritdoc />
    public void WaitForGpu(Handle window) => GpuWaits++;

    /// <inheritdoc />
    public void SetTitle(Handle window, string title) => Titles.Add(title);

    /// <inheritdoc />
    public bool OwnsEvent(Handle window, Handle evt) => _events[Id(evt)].Own;

    /// <inheritdoc />
    public int EventType(Handle evt) => _events[Id(evt)].Type;

    /// <inheritdoc />
    public WindowPoint EventLocation(Handle evt) => new(_events[Id(evt)].X, _events[Id(evt)].Y);

    /// <inheritdoc />
    public int ClickCount(Handle evt)
    {
        FakeCocoaEvent value = _events[Id(evt)];
        return value.Type is 1 or 2 or 3 or 4 or 25 or 26 ? value.Clicks : throw new InvalidOperationException("clickCount is only valid for mouse-button events.");
    }

    public void Dispose()
    {
        foreach (SKSurface picture in _pictures.Values)
        {
            picture.Dispose();
        }

        _pictures.Clear();
        LastPresented?.Dispose();
        LastSharedWrite?.Dispose();
    }

    /// <summary>
    /// Opens a desktop window over this GPU window, after registering it, the given Cocoa loop and a Mac whose graphics
    /// pass the browser check on the test's layer.
    /// </summary>
    /// <param name="layer">The test's layer.</param>
    /// <param name="cocoa">The Cocoa loop.</param>
    /// <returns>The open window, closed when disposed.</returns>
    internal MacGpuWindow OpenWindow(TestLayer layer, FakeCocoaEventLoop cocoa)
    {
        _ = layer
            .Use<IMetalWindow>(this)
            .Use<IAppKitApplication>(cocoa)
            .Use(FakePlatformSystem.Create("Macmini9,1"))
            .Use<IMetalRendererProbe>(new FakeMetalRendererProbe())
            .Shared<IBrowserGraphicsCheck>(_ => new BrowserGraphicsCheck());
        var window = new MacGpuWindow();
        window.Open(MacGpuWindow.Width, MacGpuWindow.Height, new CallbackFailures());
        return window;
    }

    /// <summary>Registers a fake Cocoa event.</summary>
    /// <param name="evt">The event's identity.</param>
    /// <param name="value">The event.</param>
    /// <summary>Lets the held-back GPU finish everything signalled so far.</summary>
    internal void FinishGpu()
    {
        HoldGpu = false;
        foreach (Handle signal in _signals.Keys.ToList())
        {
            _signals[signal] = SignalsSent[^1];
        }
    }

    internal void AddEvent(nint evt, FakeCocoaEvent value) => _events[evt] = value;

    // The fake event's identity, from the event handle the fake Cocoa loop or a test made.
    private static nint Id(Handle evt) => ((AppKitEvent)evt).Value;

    private static RetainedObject Empty() => RetainedObject.Own(0, RetainedObject.Release.ObjectiveC);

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
