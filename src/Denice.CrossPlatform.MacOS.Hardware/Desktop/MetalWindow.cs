// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.CrossPlatform.MacOS.Native;
using SkiaSharp;

namespace Denice.CrossPlatform.MacOS.Hardware.Desktop;

/// <summary>
/// The owned <see cref="IMetalWindow"/> adapter: the single owner of the AppKit window, its <c>CAMetalLayer</c>, the
/// Metal device and queue, IOSurface texture import, and the Skia Metal context. Each member is one thin native step;
/// the decisions about what to draw, at which size, and when, belong to the desktop that holds the interface. It is
/// <c>internal</c> with a <c>private</c> constructor and handed out only as its interface. It is the native owner of Metal,
/// QuartzCore and IOSurface (its <c>LibraryImport</c> declarations are its own private members) and reaches every
/// Objective-C object — the AppKit window and view hosting the layer included — through <see cref="IObjectiveCRuntime"/>.
/// Every retained native object is a <see cref="RetainedObject"/>, which releases it, on the main thread where AppKit
/// requires it, even if the window is abandoned.
/// </summary>
internal sealed partial class MetalWindow : IMetalWindow
{
    private const nuint BgraMetalFormat = 80;
    private const nuint RgbaMetalFormat = 70;
    private const nint ShaderReadUsage = 1;
    private const nint ShaderReadRenderTargetUsage = 5;

    // MTLGPUFamilyMac2 in Metal's MTLGPUFamily enumeration.
    private const nint GpuFamilyMac2 = 2002;
    private const string QuartzCore = "/System/Library/Frameworks/QuartzCore.framework/QuartzCore";

    private static readonly IObjectiveCRuntime Runtime = ObjectiveCRuntime.Shared;
    private readonly RetainedObject _device;
    private readonly RetainedObject _queue;
    private readonly GRContext _context;
    private readonly RetainedObject _window;
    private readonly RetainedObject _layer;
    private CocoaSize _drawableSize;
    private bool _disposed;

    // Private constructor (Wall 1): only this class's own factory constructs it.
    private MetalWindow(string title, int width, int height)
    {
        nint device = MTLCreateSystemDefaultDevice();
        if (device == 0)
        {
            throw new InvalidOperationException("DENICE requires a Metal GPU.");
        }

        _device = Runtime.Own(device);
        nint queue = Runtime.Call(_device, "newCommandQueue");
        _queue = Runtime.Own(queue);
        using var backend = new GRMtlBackendContext { DeviceHandle = device, QueueHandle = queue };
        _context = GRContext.CreateMetal(backend);
        _ = NativeLibrary.Load(QuartzCore);
        _window = Runtime.OwnOnMainThread(Runtime.Send(Runtime.Call(Runtime.Class("NSWindow"), "alloc"), Runtime.Selector("initWithContentRect:styleMask:backing:defer:"), new CocoaRect(new CocoaPoint(120, 100), new CocoaSize(width, height)), 15, 2, 0));
        Runtime.Call(_window, "setReleasedWhenClosed:", 0);
        SetTitle(title);
        nint view = Runtime.Call(_window, "contentView");
        Runtime.Call(view, "setWantsLayer:", 1);
        nint layer = Runtime.Call(Runtime.Class("CAMetalLayer"), "new");
        _layer = Runtime.OwnOnMainThread(layer);
        Runtime.Call(layer, "setDevice:", device);
        Runtime.Call(layer, "setPixelFormat:", (nint)BgraMetalFormat);
        Runtime.Call(layer, "setFramebufferOnly:", 0);
        Runtime.Call(view, "setLayer:", layer);
        Runtime.Call(_window, "setAcceptsMouseMovedEvents:", 1);
        Runtime.Call(_window, "center");

        // Tim: start "max screen as much as the OS will easily allow": the standard zoom fills the screen's usable area.
        Runtime.Call(_window, "zoom:", 0);
        Runtime.Call(_window, "makeKeyAndOrderFront:", 0);
    }

    /// <inheritdoc />
    public bool IsVisible => Runtime.SendBool(_window, Runtime.Selector("isVisible"));

    /// <inheritdoc />
    public WindowGeometry Geometry
    {
        get
        {
            CocoaRect bounds = Runtime.SendRect(Runtime.Call(_window, "contentView"), Runtime.Selector("bounds"));
            return new WindowGeometry(bounds.Size.Width, bounds.Size.Height, Runtime.SendDouble(_window, Runtime.Selector("backingScaleFactor")));
        }
    }

    /// <inheritdoc />
    public SKSurface CreateSurface(int width, int height) =>
        SKSurface.Create(_context, false, new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));

    /// <inheritdoc />
    public void DrawFromSharedSurface(nint surface, SKColorType colorType, int width, int height, Action<SKImage> draw)
    {
        ArgumentNullException.ThrowIfNull(draw);
        nuint format = colorType switch
        {
            SKColorType.Bgra8888 => BgraMetalFormat,
            SKColorType.Rgba8888 => RgbaMetalFormat,
            _ => throw new ArgumentOutOfRangeException(nameof(colorType), colorType, "Shared surfaces are BGRA or RGBA."),
        };
        nint texture = ImportSurface(surface, format, width, height, ShaderReadUsage);
        try
        {
            using var backend = new GRBackendTexture(width, height, false, new GRMtlTextureInfo(texture));
            using SKImage image = SKImage.FromTexture(_context, backend, GRSurfaceOrigin.TopLeft, colorType, SKAlphaType.Premul);
            draw(image);
            _context.Flush(true, true);
        }
        finally
        {
            Runtime.Release(texture);
        }
    }

    /// <inheritdoc />
    public void DrawToSharedSurface(nint surface, int width, int height, Action<SKCanvas> draw)
    {
        ArgumentNullException.ThrowIfNull(draw);
        nint texture = ImportSurface(surface, BgraMetalFormat, width, height, ShaderReadRenderTargetUsage);
        try
        {
            using var backend = new GRBackendTexture(width, height, false, new GRMtlTextureInfo(texture));
            using SKSurface target = Wrap(backend);
            draw(target.Canvas);
            target.Flush();
            _context.Flush(true, true);
        }
        finally
        {
            Runtime.Release(texture);
        }
    }

    /// <inheritdoc />
    public bool Present(int width, int height, Action<SKCanvas> draw)
    {
        ArgumentNullException.ThrowIfNull(draw);

        // Set only when it changes: the frames thread presents, and the layer keeps its drawable size between frames.
        var size = new CocoaSize(width, height);
        if (size != _drawableSize)
        {
            Runtime.Send(_layer, Runtime.Selector("setDrawableSize:"), size);
            _drawableSize = size;
        }

        nint drawable = Runtime.Call(_layer, "nextDrawable");
        if (drawable == 0)
        {
            return false;
        }

        nint texture = Runtime.Call(drawable, "texture");
        using var backend = new GRBackendTexture(width, height, false, new GRMtlTextureInfo(texture));
        using SKSurface destination = Wrap(backend);
        draw(destination.Canvas);
        destination.Flush();
        _context.Flush();
        nint command = Runtime.Call(_queue, "commandBuffer");
        Runtime.Call(command, "presentDrawable:", drawable);
        Runtime.Call(command, "commit");
        return true;
    }

    /// <inheritdoc />
    public void WaitForGpu() => _context.Flush(true, true);

    /// <inheritdoc />
    public void SetTitle(string title) => Runtime.Call(_window, "setTitle:", Runtime.NewString(title));

    /// <inheritdoc />
    public bool OwnsEvent(nint evt) => Runtime.Call(evt, "windowNumber") == Runtime.Call(_window, "windowNumber");

    /// <inheritdoc />
    public int EventType(nint evt) => (int)Runtime.Call(evt, "type");

    /// <inheritdoc />
    public WindowPoint EventLocation(nint evt)
    {
        CocoaPoint point = Runtime.SendPoint(evt, Runtime.Selector("locationInWindow"));
        return new WindowPoint(point.X, point.Y);
    }

    /// <inheritdoc />
    public int ClickCount(nint evt) => (int)Runtime.Call(evt, "clickCount");

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _context.Flush(true, true);
        _context.Dispose();
        Runtime.Call(_window, "close");
        _window.Dispose();
        _layer.Dispose();
        _queue.Dispose();
        _device.Dispose();
    }

    /// <summary>Creates the window on screen with its Metal device, layer and Skia context.</summary>
    /// <param name="title">The window title.</param>
    /// <param name="width">The initial content width in points.</param>
    /// <param name="height">The initial content height in points.</param>
    /// <returns>The window, as its interface.</returns>
    internal static IMetalWindow Create(string title, int width, int height) => new MetalWindow(title, width, height);

    /// <summary>
    /// Reads the Metal device facts Chromium's Metal renderer (ANGLE) checks, without opening a window: whether the system
    /// default device exists, its name, and whether it reports <c>supportsFamily:MTLGPUFamilyMac2</c>. This window is the
    /// owner of the Metal library, so <see cref="MetalRendererProbe"/> reads the device through it.
    /// </summary>
    /// <returns>The facts.</returns>
    internal static MetalRendererFacts ReadRendererFacts()
    {
        nint created = MTLCreateSystemDefaultDevice();
        if (created == 0)
        {
            return new MetalRendererFacts(null, false, false);
        }

        using RetainedObject device = Runtime.Own(created);
        string? name = Runtime.ReadString(Runtime.Call(device, "name"));
        return new MetalRendererFacts(name, true, Runtime.SendBool(device, Runtime.Selector("supportsFamily:"), GpuFamilyMac2));
    }

    [LibraryImport("/System/Library/Frameworks/Metal.framework/Metal")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint MTLCreateSystemDefaultDevice();

    private SKSurface Wrap(GRBackendTexture texture) =>
        SKSurface.Create(_context, texture, GRSurfaceOrigin.TopLeft, SKColorType.Bgra8888);

    private nint ImportSurface(nint surface, nuint format, int width, int height, nint usage)
    {
        nint descriptor = Runtime.Send(Runtime.Class("MTLTextureDescriptor"), Runtime.Selector("texture2DDescriptorWithPixelFormat:width:height:mipmapped:"), format, (nuint)width, (nuint)height, 0);
        Runtime.Call(descriptor, "setUsage:", usage);
        Runtime.Call(descriptor, "setStorageMode:", 0);
        nint texture = Runtime.Send(_device, Runtime.Selector("newTextureWithDescriptor:iosurface:plane:"), descriptor, surface, 0);
        return texture != 0 ? texture : throw new IOException("Cannot import the shared IOSurface as a Metal texture.");
    }
}
