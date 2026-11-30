// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.CrossPlatform.Desktop;
using SkiaSharp;

namespace Denice.CrossPlatform.MacOS.Hardware.Desktop;

/// <summary>
/// The owned <see cref="IMetalWindow"/> adapter: the single owner of the AppKit window, its <c>CAMetalLayer</c>, the
/// Metal device and queue, IOSurface texture import, and the Skia Metal context. Each member is one thin native step;
/// the decisions about what to draw, at which size, and when, belong to the desktop that holds the interface. It is
/// <c>internal</c> with a <c>private</c> constructor and handed out only as its interface. Every retained native object is
/// a <see cref="MetalObject"/>, which releases it, on the main thread where AppKit requires it, even if the window is
/// abandoned.
/// </summary>
internal sealed class MetalWindow : IMetalWindow
{
    private const nuint BgraMetalFormat = 80;
    private const nuint RgbaMetalFormat = 70;
    private const nint ShaderReadUsage = 1;
    private const nint ShaderReadRenderTargetUsage = 5;
    private const string QuartzCore = "/System/Library/Frameworks/QuartzCore.framework/QuartzCore";

    private readonly MetalObject _device;
    private readonly MetalObject _queue;
    private readonly GRContext _context;
    private readonly MetalObject _window;
    private readonly MetalObject _layer;
    private readonly OrbScene _orb;
    private bool _disposed;

    // Private constructor (Wall 1): only this class's own factory constructs it.
    private MetalWindow(string title, int width, int height)
    {
        nint device = MetalNative.MTLCreateSystemDefaultDevice();
        if (device == 0)
        {
            throw new InvalidOperationException("DENICE requires a Metal GPU.");
        }

        _device = MetalObject.Metal(device);
        nint queue = MetalNative.Call(_device, "newCommandQueue");
        _queue = MetalObject.Metal(queue);
        using var backend = new GRMtlBackendContext { DeviceHandle = device, QueueHandle = queue };
        _context = GRContext.CreateMetal(backend);
        _ = NativeLibrary.Load(QuartzCore);
        _window = MetalObject.MainThread(MetalNative.Window(MetalNative.Call(MetalNative.GetClass("NSWindow"), "alloc"), MetalNative.Selector("initWithContentRect:styleMask:backing:defer:"), new MetalNative.Rect(new MetalNative.Point(120, 100), new MetalNative.Size(width, height)), 15, 2, 0));
        MetalNative.Call(_window, "setReleasedWhenClosed:", 0);
        SetTitle(title);
        nint view = MetalNative.Call(_window, "contentView");
        MetalNative.Call(view, "setWantsLayer:", 1);
        nint layer = MetalNative.Call(MetalNative.GetClass("CAMetalLayer"), "new");
        _layer = MetalObject.MainThread(layer);
        MetalNative.Call(layer, "setDevice:", device);
        MetalNative.Call(layer, "setPixelFormat:", (nint)BgraMetalFormat);
        MetalNative.Call(layer, "setFramebufferOnly:", 0);
        MetalNative.Call(view, "setLayer:", layer);
        MetalNative.Call(_window, "setAcceptsMouseMovedEvents:", 1);
        MetalNative.Call(_window, "center");
        MetalNative.Call(_window, "makeKeyAndOrderFront:", 0);
        _orb = OrbScene.Create(_context);
    }

    /// <inheritdoc />
    public bool IsVisible => MetalNative.GetBool(_window, MetalNative.Selector("isVisible")) != 0;

    /// <inheritdoc />
    public WindowGeometry Geometry
    {
        get
        {
            MetalNative.GetRect(out MetalNative.Rect bounds, MetalNative.Call(_window, "contentView"), MetalNative.Selector("bounds"));
            return new WindowGeometry(bounds.Size.Width, bounds.Size.Height, MetalNative.GetDouble(_window, MetalNative.Selector("backingScaleFactor")));
        }
    }

    /// <inheritdoc />
    public SKSurface CreateSurface(int width, int height) =>
        SKSurface.Create(_context, false, new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));

    /// <inheritdoc />
    public void DrawOrb(SKCanvas canvas, double seconds) => _orb.Draw(canvas, seconds);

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
            MetalNative.Release(texture);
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
            MetalNative.Release(texture);
        }
    }

    /// <inheritdoc />
    public bool Present(int width, int height, Action<SKCanvas> draw)
    {
        ArgumentNullException.ThrowIfNull(draw);
        MetalNative.SetSize(_layer, MetalNative.Selector("setDrawableSize:"), new MetalNative.Size(width, height));
        nint drawable = MetalNative.Call(_layer, "nextDrawable");
        if (drawable == 0)
        {
            return false;
        }

        nint texture = MetalNative.Call(drawable, "texture");
        using var backend = new GRBackendTexture(width, height, false, new GRMtlTextureInfo(texture));
        using SKSurface destination = Wrap(backend);
        draw(destination.Canvas);
        destination.Flush();
        _context.Flush();
        nint command = MetalNative.Call(_queue, "commandBuffer");
        MetalNative.Call(command, "presentDrawable:", drawable);
        MetalNative.Call(command, "commit");
        return true;
    }

    /// <inheritdoc />
    public void WaitForGpu() => _context.Flush(true, true);

    /// <inheritdoc />
    public void SetTitle(string title) => MetalNative.Call(_window, "setTitle:", MetalNative.Text(title));

    /// <inheritdoc />
    public bool OwnsEvent(nint evt) => MetalNative.Call(evt, "windowNumber") == MetalNative.Call(_window, "windowNumber");

    /// <inheritdoc />
    public int EventType(nint evt) => (int)MetalNative.Call(evt, "type");

    /// <inheritdoc />
    public WindowPoint EventLocation(nint evt)
    {
        MetalNative.Point point = MetalNative.GetPoint(evt, MetalNative.Selector("locationInWindow"));
        return new WindowPoint(point.X, point.Y);
    }

    /// <inheritdoc />
    public int ClickCount(nint evt) => (int)MetalNative.Call(evt, "clickCount");

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _context.Flush(true, true);
        _orb.Dispose();
        _context.Dispose();
        MetalNative.Call(_window, "close");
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

    private SKSurface Wrap(GRBackendTexture texture) =>
        SKSurface.Create(_context, texture, GRSurfaceOrigin.TopLeft, SKColorType.Bgra8888);

    private nint ImportSurface(nint surface, nuint format, int width, int height, nint usage)
    {
        nint descriptor = MetalNative.TextureDescriptor(MetalNative.GetClass("MTLTextureDescriptor"), MetalNative.Selector("texture2DDescriptorWithPixelFormat:width:height:mipmapped:"), format, (nuint)width, (nuint)height, 0);
        MetalNative.Call(descriptor, "setUsage:", usage);
        MetalNative.Call(descriptor, "setStorageMode:", 0);
        nint texture = MetalNative.Send(_device, MetalNative.Selector("newTextureWithDescriptor:iosurface:plane:"), descriptor, surface, 0);
        return texture != 0 ? texture : throw new IOException("Cannot import the shared IOSurface as a Metal texture.");
    }
}
