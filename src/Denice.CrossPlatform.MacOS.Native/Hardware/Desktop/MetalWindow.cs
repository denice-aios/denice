// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.MacOS.Native;
using Denice.CrossPlatform.MacOS.Native.Hardware.Recording;
using SkiaSharp;
using Xilium.CefGlue;

namespace Denice.CrossPlatform.MacOS.Native.Hardware.Desktop;

/// <summary>
/// The owned <see cref="IMetalWindow"/> adapter: the single owner of the AppKit window, its <c>CAMetalLayer</c>, the
/// Metal device and queues, IOSurface texture import, owned picture textures, shared events, and the Skia Metal contexts.
/// Each member is one thin native step on a window's <see cref="MetalWindowState"/> or on the import side, picture or
/// signal made from it; the decisions about what to draw, at which size, and when, belong to the desktop that keeps the
/// state. It is <c>internal</c>, made only in its assembly's <c>Registration.Register</c> and handed out only as its
/// interface. It is the native owner of Metal, QuartzCore and IOSurface (its <c>LibraryImport</c> declarations are its
/// own private members) and reaches every Objective-C object — the AppKit window and view hosting the layer included —
/// through <see cref="IObjectiveCRuntime"/>. Every retained native object is a <see cref="RetainedObject"/>, which
/// releases it, on the main thread where AppKit requires it, even if the window is abandoned.
/// </summary>
internal sealed partial class MetalWindow : IMetalWindow
{
    private const nuint BgraMetalFormat = 80;
    private const nuint RgbaMetalFormat = 70;
    private const nint ShaderReadUsage = 1;
    private const nint ShaderReadRenderTargetUsage = 5;

    // MTLStorageMode: shared (CPU and GPU) for IOSurface-backed textures, private (GPU only) for owned pictures.
    private const nint SharedStorage = 0;
    private const nint PrivateStorage = 2;

    // MTLGPUFamilyMac2 in Metal's MTLGPUFamily enumeration.
    private const nint GpuFamilyMac2 = 2002;
    private const string QuartzCore = "/System/Library/Frameworks/QuartzCore.framework/QuartzCore";

    // A system framework is never unloaded while the process runs: it is loaded once and its handle kept for the process
    // here, in its owner.
    private static nint quartzCoreLibrary;

    /// <summary>
    /// Initializes a new instance of the <see cref="MetalWindow"/> class. Made only in the assembly's Register
    /// method.
    /// </summary>
    internal MetalWindow()
    {
    }

    /// <inheritdoc />
    public Handle Open(string title, int width, int height)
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
        GRContext context = CreateContext(created, queue);
        if (quartzCoreLibrary == 0)
        {
            quartzCoreLibrary = NativeLibrary.Load(QuartzCore);
        }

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
        return new OpenMetalWindow(state);
    }

    /// <inheritdoc />
    public void Close(Handle window)
    {
        MetalWindowState windowState = OwnHandles.State<MetalWindowState>(window);
        if (windowState.IsClosed)
        {
            return;
        }

        windowState.IsClosed = true;
        windowState.Context.Flush(true, true);
        windowState.Context.Dispose();
        ServiceLookup.Get<IObjectiveCRuntime>().Call(windowState.Window, "close");
        windowState.Window.Dispose();
        windowState.Layer.Dispose();
        windowState.Queue.Dispose();
        windowState.Device.Dispose();
    }

    /// <inheritdoc />
    public bool IsVisible(Handle window)
    {
        MetalWindowState windowState = OwnHandles.State<MetalWindowState>(window);
        IObjectiveCRuntime runtime = ServiceLookup.Get<IObjectiveCRuntime>();
        return runtime.SendBool(windowState.Window, runtime.Selector("isVisible"));
    }

    /// <inheritdoc />
    public WindowGeometry Geometry(Handle window)
    {
        MetalWindowState windowState = OwnHandles.State<MetalWindowState>(window);
        IObjectiveCRuntime runtime = ServiceLookup.Get<IObjectiveCRuntime>();
        CocoaRect bounds = runtime.SendRect(runtime.Call(windowState.Window, "contentView"), runtime.Selector("bounds"));
        return new WindowGeometry(bounds.Size.Width, bounds.Size.Height, runtime.SendDouble(windowState.Window, runtime.Selector("backingScaleFactor")));
    }

    /// <inheritdoc />
    public SKSurface CreateSurface(Handle window, int width, int height)
    {
        MetalWindowState windowState = OwnHandles.State<MetalWindowState>(window);
        return SKSurface.Create(windowState.Context, false, new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
    }

    /// <inheritdoc />
    public Handle BorrowFrame(CefAcceleratedPaintInfo info) => BorrowedSurface.From(info);

    /// <inheritdoc />
    public void CopyToPicture(Handle window, Handle import, Handle surface, SKColorType colorType, MetalPicture picture)
    {
        MetalWindowState windowState = OwnHandles.State<MetalWindowState>(window);
        MetalImportState importState = OwnHandles.State<MetalImportState>(import);
        nint borrowed = OwnHandles.Pointer<BorrowedSurface>(surface);
        ArgumentNullException.ThrowIfNull(picture);
        nuint format = colorType switch
        {
            SKColorType.Bgra8888 => BgraMetalFormat,
            SKColorType.Rgba8888 => RgbaMetalFormat,
            _ => throw new ArgumentOutOfRangeException(nameof(colorType), colorType, "Shared surfaces are BGRA or RGBA."),
        };
        IObjectiveCRuntime runtime = ServiceLookup.Get<IObjectiveCRuntime>();
        nint texture = ImportSurface(runtime, windowState, borrowed, format, picture.Width, picture.Height, ShaderReadUsage);
        try
        {
            using SKImage image = Image(importState.Context, texture, colorType, picture.Width, picture.Height);
            Render(importState.Context, picture.Handle, picture.Width, picture.Height, wait: true, canvas =>
            {
                canvas.Clear(SKColors.Transparent);
                canvas.DrawImage(image, 0, 0, SKSamplingOptions.Default);
            });
        }
        finally
        {
            runtime.Release(texture);
        }
    }

    /// <inheritdoc />
    public void DrawToSharedSurface(Handle window, PixelBufferState buffer, int width, int height, Action<SKCanvas> draw)
    {
        MetalWindowState windowState = OwnHandles.State<MetalWindowState>(window);
        ArgumentNullException.ThrowIfNull(buffer);
        ArgumentNullException.ThrowIfNull(draw);
        IObjectiveCRuntime runtime = ServiceLookup.Get<IObjectiveCRuntime>();
        nint texture = ImportSurface(runtime, windowState, ServiceLookup.Get<IPixelBuffer>().Surface(buffer), BgraMetalFormat, width, height, ShaderReadRenderTargetUsage);
        try
        {
            Render(windowState.Context, texture, width, height, wait: false, draw);
        }
        finally
        {
            runtime.Release(texture);
        }
    }

    /// <inheritdoc />
    public bool Present(Handle window, int width, int height, Action<SKCanvas> draw)
    {
        MetalWindowState windowState = OwnHandles.State<MetalWindowState>(window);
        ArgumentNullException.ThrowIfNull(draw);
        IObjectiveCRuntime runtime = ServiceLookup.Get<IObjectiveCRuntime>();

        // Set only when it changes: the frames thread presents, and the layer keeps its drawable size between frames.
        var size = new CocoaSize(width, height);
        if (size != windowState.DrawableSize)
        {
            runtime.Send(windowState.Layer, runtime.Selector("setDrawableSize:"), size);
            windowState.DrawableSize = size;
        }

        nint drawable = runtime.Call(windowState.Layer, "nextDrawable");
        if (drawable == 0)
        {
            return false;
        }

        nint texture = runtime.Call(drawable, "texture");
        using var backend = new GRBackendTexture(width, height, false, new GRMtlTextureInfo(texture));
        using SKSurface destination = Wrap(windowState.Context, backend);
        draw(destination.Canvas);
        destination.Flush();
        windowState.Context.Flush();
        nint command = runtime.Call(windowState.Queue, "commandBuffer");
        runtime.Call(command, "presentDrawable:", drawable);
        runtime.Call(command, "commit");
        return true;
    }

    /// <inheritdoc />
    public Handle OpenImport(Handle window)
    {
        MetalWindowState windowState = OwnHandles.State<MetalWindowState>(window);
        IObjectiveCRuntime runtime = ServiceLookup.Get<IObjectiveCRuntime>();
        nint queue = runtime.Call(windowState.Device, "newCommandQueue");
        if (queue == 0)
        {
            throw new InvalidOperationException("Cannot create the import command queue.");
        }

        RetainedObject ownedQueue = runtime.Own(queue);
        return new MetalImport(new MetalImportState(ownedQueue, CreateContext(runtime.Call(queue, "device"), queue)));
    }

    /// <inheritdoc />
    public void CloseImport(Handle import)
    {
        MetalImportState importState = OwnHandles.State<MetalImportState>(import);
        if (importState.IsClosed)
        {
            return;
        }

        importState.IsClosed = true;
        importState.Context.Flush(true, true);
        importState.Context.Dispose();
        importState.Queue.Dispose();
    }

    /// <inheritdoc />
    public MetalPicture CreatePicture(Handle window, int width, int height)
    {
        MetalWindowState windowState = OwnHandles.State<MetalWindowState>(window);
        IObjectiveCRuntime runtime = ServiceLookup.Get<IObjectiveCRuntime>();
        nint descriptor = TextureDescriptor(runtime, BgraMetalFormat, width, height, ShaderReadRenderTargetUsage, PrivateStorage);
        nint texture = runtime.Call(windowState.Device, "newTextureWithDescriptor:", descriptor);
        return texture != 0 ? new MetalPicture(runtime.Own(texture), texture, width, height) : throw new InvalidOperationException("Cannot create a picture texture.");
    }

    /// <inheritdoc />
    public void ReleasePicture(MetalPicture picture)
    {
        ArgumentNullException.ThrowIfNull(picture);
        picture.Texture.Dispose();
    }

    /// <inheritdoc />
    public void DrawToPicture(Handle import, MetalPicture picture, Action<SKCanvas> draw)
    {
        MetalImportState importState = OwnHandles.State<MetalImportState>(import);
        ArgumentNullException.ThrowIfNull(picture);
        ArgumentNullException.ThrowIfNull(draw);
        Render(importState.Context, picture.Handle, picture.Width, picture.Height, wait: true, draw);
    }

    /// <inheritdoc />
    public SKImage WrapPicture(Handle window, MetalPicture picture)
    {
        MetalWindowState windowState = OwnHandles.State<MetalWindowState>(window);
        ArgumentNullException.ThrowIfNull(picture);
        return Image(windowState.Context, picture.Handle, SKColorType.Bgra8888, picture.Width, picture.Height);
    }

    /// <inheritdoc />
    public Handle CreateSignal(Handle window)
    {
        MetalWindowState windowState = OwnHandles.State<MetalWindowState>(window);
        IObjectiveCRuntime runtime = ServiceLookup.Get<IObjectiveCRuntime>();
        nint sharedEvent = runtime.Call(windowState.Device, "newSharedEvent");
        return sharedEvent != 0 ? new MetalSignal(new MetalSignalState(runtime.Own(sharedEvent))) : throw new InvalidOperationException("Cannot create a Metal shared event.");
    }

    /// <inheritdoc />
    public void ReleaseSignal(Handle signal)
    {
        MetalSignalState signalState = OwnHandles.State<MetalSignalState>(signal);
        signalState.Event.Dispose();
    }

    /// <inheritdoc />
    public void Signal(Handle window, Handle signal, ulong value)
    {
        MetalWindowState windowState = OwnHandles.State<MetalWindowState>(window);
        MetalSignalState signalState = OwnHandles.State<MetalSignalState>(signal);
        IObjectiveCRuntime runtime = ServiceLookup.Get<IObjectiveCRuntime>();

        // Skia's recorded work is submitted first, so the signalState follows every step drawn on the context so far.
        windowState.Context.Flush(true, false);
        nint command = runtime.Call(windowState.Queue, "commandBuffer");
        runtime.Send(command, runtime.Selector("encodeSignalEvent:value:"), signalState.Event, value);
        runtime.Call(command, "commit");
    }

    /// <inheritdoc />
    public ulong SignaledValue(Handle signal)
    {
        MetalSignalState signalState = OwnHandles.State<MetalSignalState>(signal);
        return unchecked((ulong)ServiceLookup.Get<IObjectiveCRuntime>().Call(signalState.Event, "signaledValue"));
    }

    /// <inheritdoc />
    public void WaitForGpu(Handle window)
    {
        MetalWindowState windowState = OwnHandles.State<MetalWindowState>(window);
        windowState.Context.Flush(true, true);
    }

    /// <inheritdoc />
    public void SetTitle(Handle window, string title)
    {
        MetalWindowState windowState = OwnHandles.State<MetalWindowState>(window);
        IObjectiveCRuntime runtime = ServiceLookup.Get<IObjectiveCRuntime>();
        runtime.Call(windowState.Window, "setTitle:", runtime.NewString(title));
    }

    /// <inheritdoc />
    public bool OwnsEvent(Handle window, Handle evt)
    {
        MetalWindowState windowState = OwnHandles.State<MetalWindowState>(window);
        IObjectiveCRuntime runtime = ServiceLookup.Get<IObjectiveCRuntime>();
        return runtime.Call(OwnHandles.Pointer<AppKitEvent>(evt), "windowNumber") == runtime.Call(windowState.Window, "windowNumber");
    }

    /// <inheritdoc />
    public int EventType(Handle evt) => (int)ServiceLookup.Get<IObjectiveCRuntime>().Call(OwnHandles.Pointer<AppKitEvent>(evt), "type");

    /// <inheritdoc />
    public WindowPoint EventLocation(Handle evt)
    {
        IObjectiveCRuntime runtime = ServiceLookup.Get<IObjectiveCRuntime>();
        CocoaPoint point = runtime.SendPoint(OwnHandles.Pointer<AppKitEvent>(evt), runtime.Selector("locationInWindow"));
        return new WindowPoint(point.X, point.Y);
    }

    /// <inheritdoc />
    public int ClickCount(Handle evt) => (int)ServiceLookup.Get<IObjectiveCRuntime>().Call(OwnHandles.Pointer<AppKitEvent>(evt), "clickCount");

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

    private static GRContext CreateContext(nint device, nint queue)
    {
        using var backend = new GRMtlBackendContext { DeviceHandle = device, QueueHandle = queue };
        return GRContext.CreateMetal(backend);
    }

    private static SKSurface Wrap(GRContext context, GRBackendTexture texture) =>
        SKSurface.Create(context, texture, GRSurfaceOrigin.TopLeft, SKColorType.Bgra8888);

    // Skia retains the texture for the image's lifetime; the backend description is only read while the image is made.
    private static SKImage Image(GRContext context, nint texture, SKColorType colorType, int width, int height)
    {
        using var backend = new GRBackendTexture(width, height, false, new GRMtlTextureInfo(texture));
        return SKImage.FromTexture(context, backend, GRSurfaceOrigin.TopLeft, colorType, SKAlphaType.Premul);
    }

    // Renders into a BGRA texture on one context and submits it; when asked, waits for that context's own work.
    private static void Render(GRContext context, nint texture, int width, int height, bool wait, Action<SKCanvas> draw)
    {
        using var backend = new GRBackendTexture(width, height, false, new GRMtlTextureInfo(texture));
        using SKSurface target = Wrap(context, backend);
        draw(target.Canvas);
        target.Flush();
        context.Flush(true, wait);
    }

    private static nint TextureDescriptor(IObjectiveCRuntime runtime, nuint format, int width, int height, nint usage, nint storage)
    {
        nint descriptor = runtime.Send(runtime.Class("MTLTextureDescriptor"), runtime.Selector("texture2DDescriptorWithPixelFormat:width:height:mipmapped:"), format, (nuint)width, (nuint)height, 0);
        runtime.Call(descriptor, "setUsage:", usage);
        runtime.Call(descriptor, "setStorageMode:", storage);
        return descriptor;
    }

    private static nint ImportSurface(IObjectiveCRuntime runtime, MetalWindowState window, nint surface, nuint format, int width, int height, nint usage)
    {
        nint descriptor = TextureDescriptor(runtime, format, width, height, usage, SharedStorage);
        nint texture = runtime.Send(window.Device, runtime.Selector("newTextureWithDescriptor:iosurface:plane:"), descriptor, surface, 0);
        return texture != 0 ? texture : throw new IOException("Cannot import the shared IOSurface as a Metal texture.");
    }
}
