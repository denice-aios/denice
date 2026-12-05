// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.Composition;
using Denice.CrossPlatform.MacOS.Native;
using SkiaSharp;

namespace Denice.CrossPlatform.MacOS.Hardware.Desktop;

/// <summary>
/// The owned <see cref="IMetalWindow"/> adapter: the single owner of the AppKit window, its <c>CAMetalLayer</c>, the
/// Metal device and queue, IOSurface texture import, and the Skia Metal context. Each member is one thin native step on a
/// window's <see cref="MetalWindowState"/>; the decisions about what to draw, at which size, and when, belong to the
/// desktop that keeps the state. It is <c>internal</c>, made only in its assembly's <c>Registration.Register</c> and
/// handed out only as its interface. It is the native owner of Metal, QuartzCore and IOSurface (its <c>LibraryImport</c>
/// declarations are its own private members) and reaches every Objective-C object — the AppKit window and view hosting
/// the layer included — through <see cref="IObjectiveCRuntime"/>. Every retained native object is a
/// <see cref="RetainedObject"/>, which releases it, on the main thread where AppKit requires it, even if the window is
/// abandoned.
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

    /// <summary>
    /// Initializes a new instance of the <see cref="MetalWindow"/> class. Made only in the assembly's Register
    /// method.
    /// </summary>
    internal MetalWindow()
    {
    }

    /// <inheritdoc />
    public MetalWindowState Open(string title, int width, int height)
    {
        IObjectiveCRuntime runtime = ServiceLookup.Get<IObjectiveCRuntime>();
        nint created = MTLCreateSystemDefaultDevice();
        if (created == 0)
        {
            throw new InvalidOperationException("DENICE requires a Metal GPU.");
        }

        RetainedObject device = runtime.Own(created);
        nint queue = runtime.Call(device, "newCommandQueue");
        RetainedObject ownedQueue = runtime.Own(queue);
        using var backend = new GRMtlBackendContext { DeviceHandle = created, QueueHandle = queue };
        GRContext context = GRContext.CreateMetal(backend);
        _ = NativeLibrary.Load(QuartzCore);
        RetainedObject window = runtime.OwnOnMainThread(runtime.Send(runtime.Call(runtime.Class("NSWindow"), "alloc"), runtime.Selector("initWithContentRect:styleMask:backing:defer:"), new CocoaRect(new CocoaPoint(120, 100), new CocoaSize(width, height)), 15, 2, 0));
        runtime.Call(window, "setReleasedWhenClosed:", 0);
        runtime.Call(window, "setTitle:", runtime.NewString(title));
        nint view = runtime.Call(window, "contentView");
        runtime.Call(view, "setWantsLayer:", 1);
        nint layer = runtime.Call(runtime.Class("CAMetalLayer"), "new");
        var state = new MetalWindowState(device, ownedQueue, context, window, runtime.OwnOnMainThread(layer));
        runtime.Call(layer, "setDevice:", created);
        runtime.Call(layer, "setPixelFormat:", (nint)BgraMetalFormat);
        runtime.Call(layer, "setFramebufferOnly:", 0);
        runtime.Call(view, "setLayer:", layer);
        runtime.Call(window, "setAcceptsMouseMovedEvents:", 1);
        runtime.Call(window, "center");

        // Tim: start "max screen as much as the OS will easily allow": the standard zoom fills the screen's usable area.
        runtime.Call(window, "zoom:", 0);
        runtime.Call(window, "makeKeyAndOrderFront:", 0);
        return state;
    }

    /// <inheritdoc />
    public void Close(MetalWindowState window)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (window.IsClosed)
        {
            return;
        }

        window.IsClosed = true;
        window.Context.Flush(true, true);
        window.Context.Dispose();
        ServiceLookup.Get<IObjectiveCRuntime>().Call(window.Window, "close");
        window.Window.Dispose();
        window.Layer.Dispose();
        window.Queue.Dispose();
        window.Device.Dispose();
    }

    /// <inheritdoc />
    public bool IsVisible(MetalWindowState window)
    {
        ArgumentNullException.ThrowIfNull(window);
        IObjectiveCRuntime runtime = ServiceLookup.Get<IObjectiveCRuntime>();
        return runtime.SendBool(window.Window, runtime.Selector("isVisible"));
    }

    /// <inheritdoc />
    public WindowGeometry Geometry(MetalWindowState window)
    {
        ArgumentNullException.ThrowIfNull(window);
        IObjectiveCRuntime runtime = ServiceLookup.Get<IObjectiveCRuntime>();
        CocoaRect bounds = runtime.SendRect(runtime.Call(window.Window, "contentView"), runtime.Selector("bounds"));
        return new WindowGeometry(bounds.Size.Width, bounds.Size.Height, runtime.SendDouble(window.Window, runtime.Selector("backingScaleFactor")));
    }

    /// <inheritdoc />
    public SKSurface CreateSurface(MetalWindowState window, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(window);
        return SKSurface.Create(window.Context, false, new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
    }

    /// <inheritdoc />
    public void DrawFromSharedSurface(MetalWindowState window, nint surface, SKColorType colorType, int width, int height, Action<SKImage> draw)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(draw);
        nuint format = colorType switch
        {
            SKColorType.Bgra8888 => BgraMetalFormat,
            SKColorType.Rgba8888 => RgbaMetalFormat,
            _ => throw new ArgumentOutOfRangeException(nameof(colorType), colorType, "Shared surfaces are BGRA or RGBA."),
        };
        IObjectiveCRuntime runtime = ServiceLookup.Get<IObjectiveCRuntime>();
        nint texture = ImportSurface(runtime, window, surface, format, width, height, ShaderReadUsage);
        try
        {
            using var backend = new GRBackendTexture(width, height, false, new GRMtlTextureInfo(texture));
            using SKImage image = SKImage.FromTexture(window.Context, backend, GRSurfaceOrigin.TopLeft, colorType, SKAlphaType.Premul);
            draw(image);
            window.Context.Flush(true, true);
        }
        finally
        {
            runtime.Release(texture);
        }
    }

    /// <inheritdoc />
    public void DrawToSharedSurface(MetalWindowState window, nint surface, int width, int height, Action<SKCanvas> draw)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(draw);
        IObjectiveCRuntime runtime = ServiceLookup.Get<IObjectiveCRuntime>();
        nint texture = ImportSurface(runtime, window, surface, BgraMetalFormat, width, height, ShaderReadRenderTargetUsage);
        try
        {
            using var backend = new GRBackendTexture(width, height, false, new GRMtlTextureInfo(texture));
            using SKSurface target = Wrap(window, backend);
            draw(target.Canvas);
            target.Flush();
            window.Context.Flush(true, true);
        }
        finally
        {
            runtime.Release(texture);
        }
    }

    /// <inheritdoc />
    public bool Present(MetalWindowState window, int width, int height, Action<SKCanvas> draw)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(draw);
        IObjectiveCRuntime runtime = ServiceLookup.Get<IObjectiveCRuntime>();

        // Set only when it changes: the frames thread presents, and the layer keeps its drawable size between frames.
        var size = new CocoaSize(width, height);
        if (size != window.DrawableSize)
        {
            runtime.Send(window.Layer, runtime.Selector("setDrawableSize:"), size);
            window.DrawableSize = size;
        }

        nint drawable = runtime.Call(window.Layer, "nextDrawable");
        if (drawable == 0)
        {
            return false;
        }

        nint texture = runtime.Call(drawable, "texture");
        using var backend = new GRBackendTexture(width, height, false, new GRMtlTextureInfo(texture));
        using SKSurface destination = Wrap(window, backend);
        draw(destination.Canvas);
        destination.Flush();
        window.Context.Flush();
        nint command = runtime.Call(window.Queue, "commandBuffer");
        runtime.Call(command, "presentDrawable:", drawable);
        runtime.Call(command, "commit");
        return true;
    }

    /// <inheritdoc />
    public void WaitForGpu(MetalWindowState window)
    {
        ArgumentNullException.ThrowIfNull(window);
        window.Context.Flush(true, true);
    }

    /// <inheritdoc />
    public void SetTitle(MetalWindowState window, string title)
    {
        ArgumentNullException.ThrowIfNull(window);
        IObjectiveCRuntime runtime = ServiceLookup.Get<IObjectiveCRuntime>();
        runtime.Call(window.Window, "setTitle:", runtime.NewString(title));
    }

    /// <inheritdoc />
    public bool OwnsEvent(MetalWindowState window, nint evt)
    {
        ArgumentNullException.ThrowIfNull(window);
        IObjectiveCRuntime runtime = ServiceLookup.Get<IObjectiveCRuntime>();
        return runtime.Call(evt, "windowNumber") == runtime.Call(window.Window, "windowNumber");
    }

    /// <inheritdoc />
    public int EventType(nint evt) => (int)ServiceLookup.Get<IObjectiveCRuntime>().Call(evt, "type");

    /// <inheritdoc />
    public WindowPoint EventLocation(nint evt)
    {
        IObjectiveCRuntime runtime = ServiceLookup.Get<IObjectiveCRuntime>();
        CocoaPoint point = runtime.SendPoint(evt, runtime.Selector("locationInWindow"));
        return new WindowPoint(point.X, point.Y);
    }

    /// <inheritdoc />
    public int ClickCount(nint evt) => (int)ServiceLookup.Get<IObjectiveCRuntime>().Call(evt, "clickCount");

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

        IObjectiveCRuntime runtime = ServiceLookup.Get<IObjectiveCRuntime>();
        using RetainedObject device = runtime.Own(created);
        string? name = runtime.ReadString(runtime.Call(device, "name"));
        return new MetalRendererFacts(name, true, runtime.SendBool(device, runtime.Selector("supportsFamily:"), GpuFamilyMac2));
    }

    [LibraryImport("/System/Library/Frameworks/Metal.framework/Metal")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint MTLCreateSystemDefaultDevice();

    private static SKSurface Wrap(MetalWindowState window, GRBackendTexture texture) =>
        SKSurface.Create(window.Context, texture, GRSurfaceOrigin.TopLeft, SKColorType.Bgra8888);

    private static nint ImportSurface(IObjectiveCRuntime runtime, MetalWindowState window, nint surface, nuint format, int width, int height, nint usage)
    {
        nint descriptor = runtime.Send(runtime.Class("MTLTextureDescriptor"), runtime.Selector("texture2DDescriptorWithPixelFormat:width:height:mipmapped:"), format, (nuint)width, (nuint)height, 0);
        runtime.Call(descriptor, "setUsage:", usage);
        runtime.Call(descriptor, "setStorageMode:", 0);
        nint texture = runtime.Send(window.Device, runtime.Selector("newTextureWithDescriptor:iosurface:plane:"), descriptor, surface, 0);
        return texture != 0 ? texture : throw new IOException("Cannot import the shared IOSurface as a Metal texture.");
    }
}
