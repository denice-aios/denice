// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.CrossPlatform.Failures;
using Denice.CrossPlatform.Linux.Desktop;
using Denice.CrossPlatform.Linux.Native;
using Denice.CrossPlatform.Linux.Native.Hardware.Desktop;
using Denice.Desktop.Frames;
using Denice.Desktop.Settings;
using Denice.TestHelpers;
using SkiaSharp;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// A Linux GPU with no GPU: every native step is recorded by name and succeeds unless the test makes it fail, CPU raster
/// Skia surfaces and images stand in for the GL ones, and GL errors are scripted, so the GPU context, owned-texture and
/// DMA-BUF import logic runs on any machine. <see cref="Begin"/> puts it, its X11 display (<see cref="Window"/>) and the
/// real X11 window and its startup error scope on a test layer; <see cref="Open"/> starts a GPU context on them, and
/// <see cref="OpenWindow"/> the desktop window.
/// </summary>
internal sealed class FakeEglGraphics : IEglGraphics
{
    private readonly Queue<uint> _glErrors = new();
    private int _fencesMade;
    private SKSurface? _windowTarget;

    /// <inheritdoc />
    public Handle? Display { get; private set; }

    /// <inheritdoc />
    public Handle? NativeContext { get; private set; }

    /// <inheritdoc />
    public int LastError => Error;

    /// <inheritdoc />
    public string ClientVersion => "1.5 fake";

    /// <inheritdoc />
    public string ClientExtensions => "EGL_EXT_client_extensions";

    /// <inheritdoc />
    public bool IsSkiaAbandoned { get; private set; }

    /// <summary>Gets every native step in call order.</summary>
    internal List<string> Calls { get; } = [];

    /// <summary>Gets the names of the steps that report failure.</summary>
    internal HashSet<string> Failing { get; } = new(StringComparer.Ordinal);

    /// <summary>Gets or sets the EGL error code reported after a failure.</summary>
    internal int Error { get; set; } = 0x3009;

    /// <summary>Gets or sets the display's EGL_EXTENSIONS string.</summary>
    internal string Extensions { get; set; } = "EGL_KHR_image_base EGL_EXT_image_dma_buf_import EGL_EXT_image_dma_buf_import_modifiers EGL_KHR_surfaceless_context";

    /// <summary>Gets the GLES extension names.</summary>
    internal List<string> GlExtensions { get; } = ["GL_EXT_texture_storage", "GL_OES_EGL_image"];

    /// <summary>Gets or sets the configuration count ChooseConfig returns.</summary>
    internal int ConfigCount { get; set; } = 1;

    /// <summary>Gets or sets the X11 visual ReadVisual returns.</summary>
    internal int Visual { get; set; } = 0x21;

    /// <summary>Gets or sets the GL renderer.</summary>
    internal string Renderer { get; set; } = "Tesla T4/PCIe/SSE2";

    /// <summary>Gets or sets what CreateImportSkia reports.</summary>
    internal SkiaCreation ImportSkia { get; set; } = SkiaCreation.Ready;

    /// <summary>Gets or sets what each CopyToTexture wait reports.</summary>
    internal GlSyncWait CopyWait { get; set; } = GlSyncWait.ConditionSatisfied;

    /// <summary>Gets or sets what the zero-timeout poll of a frame fence reports.</summary>
    internal GlSyncWait FencePoll { get; set; } = GlSyncWait.AlreadySignaled;

    /// <summary>Gets the GL sync objects made and not yet deleted.</summary>
    internal HashSet<Handle> LiveFences { get; } = [];

    /// <summary>Gets or sets what CreateSkia reports.</summary>
    internal SkiaCreation Skia { get; set; } = SkiaCreation.Ready;

    /// <summary>Gets or sets the texture name CreateTexture and TextureFromImage generate.</summary>
    internal uint NextTexture { get; set; } = 7;

    /// <summary>Gets or sets the image CreateDmaBufImage returns.</summary>
    internal Handle? Image { get; set; } = new EglImage(0x1000);

    /// <summary>Gets or sets a failure thrown from the next FlushSkiaAndWait calls once this many have succeeded.</summary>
    internal int? FlushAndWaitFailsAfter { get; set; }

    /// <summary>Gets the textures created; a deleted texture's name is zero.</summary>
    internal List<GpuTexture> Textures { get; } = [];

    /// <summary>Gets what the window showed at its last swap, or <see langword="null"/> before one.</summary>
    internal SKBitmap? ShownFrame { get; private set; }

    /// <summary>Gets the texture of each <see cref="DeleteOwnedTexture"/> call, in call order.</summary>
    internal List<GpuTexture> Deleted { get; } = [];

    /// <summary>Gets the timeout, in nanoseconds, of the last CopyToTexture.</summary>
    internal ulong LastCopyTimeout { get; private set; }

    /// <summary>Gets the attributes of the last DMA-BUF image request.</summary>
    internal int[]? LastAttributes { get; private set; }

    /// <summary>Gets a value indicating whether the Skia objects were released.</summary>
    internal bool SkiaReleased { get; private set; }

    /// <summary>Gets the X11 display the window is created on; <see cref="FakeLinuxWindow.Visual"/> is null until it is.</summary>
    internal FakeLinuxWindow Window { get; } = new();

    /// <inheritdoc />
    public bool OpenDisplay(Handle x11Display)
    {
        bool success = Step(nameof(OpenDisplay));
        Display = success ? new EglDisplay(0x500) : null;
        return success;
    }

    /// <inheritdoc />
    public bool Initialize() => Step(nameof(Initialize));

    /// <inheritdoc />
    public string QueryExtensions()
    {
        Calls.Add(nameof(QueryExtensions));
        return Extensions;
    }

    /// <inheritdoc />
    public void BindGles(string displayExtensions) => Calls.Add(nameof(BindGles) + ":" + displayExtensions);

    /// <inheritdoc />
    public bool SelectGles() => Step(nameof(SelectGles));

    /// <inheritdoc />
    public bool ChooseConfig(out int count)
    {
        count = ConfigCount;
        return Step(nameof(ChooseConfig));
    }

    /// <inheritdoc />
    public bool ReadVisual(out int visual)
    {
        visual = Visual;
        return Step(nameof(ReadVisual));
    }

    /// <inheritdoc />
    public bool ReadSurfaceTypes(out int surfaceTypes)
    {
        surfaceTypes = 0x5;
        return Step(nameof(ReadSurfaceTypes));
    }

    /// <inheritdoc />
    public Handle? CreateImportContext()
    {
        bool success = Step(nameof(CreateImportContext));
        return success ? new EglImport(new EglImportState(0x700)) : null;
    }

    /// <inheritdoc />
    public bool CreateImportPbuffer(Handle import)
    {
        ArgumentNullException.ThrowIfNull(import);
        bool success = Step(nameof(CreateImportPbuffer));
        Import(import).Surface = success ? 0x710 : 0;
        return success;
    }

    /// <inheritdoc />
    public bool MakeImportCurrent(Handle import) => Step(nameof(MakeImportCurrent));

    /// <inheritdoc />
    public SkiaCreation CreateImportSkia(Handle import)
    {
        Calls.Add(nameof(CreateImportSkia));
        return ImportSkia;
    }

    /// <inheritdoc />
    public void ReleaseImportSkia(Handle import) => Calls.Add(nameof(ReleaseImportSkia));

    /// <inheritdoc />
    public bool DestroyImportPbuffer(Handle import)
    {
        ArgumentNullException.ThrowIfNull(import);
        Import(import).Surface = 0;
        return Step(nameof(DestroyImportPbuffer));
    }

    /// <inheritdoc />
    public bool DestroyImportContext(Handle import)
    {
        ArgumentNullException.ThrowIfNull(import);
        Import(import).Context = 0;
        return Step(nameof(DestroyImportContext));
    }

    /// <inheritdoc />
    public bool CreateContext()
    {
        bool success = Step(nameof(CreateContext));
        NativeContext = success ? new EglContext(0x600) : null;
        return success;
    }

    /// <inheritdoc />
    public bool CreateWindowSurface(Handle window) =>
        Step(nameof(CreateWindowSurface) + ":" + (window.TryValue<X11WindowState>(out X11WindowState? state) ? state.Window : 0));

    /// <inheritdoc />
    public bool MakeCurrent() => Step(nameof(MakeCurrent));

    /// <inheritdoc />
    public bool ReleaseCurrent() => Step(nameof(ReleaseCurrent));

    /// <inheritdoc />
    public bool SwapBuffers()
    {
        // What the window shows: its target, read as it is swapped, before the window releases it.
        if (_windowTarget is { } target)
        {
            using SKImage shown = target.Snapshot();
            ShownFrame = SKBitmap.FromImage(shown);
        }

        return Step(nameof(SwapBuffers));
    }

    /// <inheritdoc />
    public bool DestroySurface() => Step(nameof(DestroySurface));

    /// <inheritdoc />
    public bool DestroyContext() => Step(nameof(DestroyContext));

    /// <inheritdoc />
    public bool Terminate() => Step(nameof(Terminate));

    /// <inheritdoc />
    public string ReadRenderer()
    {
        Calls.Add(nameof(ReadRenderer));
        return Renderer;
    }

    /// <inheritdoc />
    public string ReadVersion()
    {
        Calls.Add(nameof(ReadVersion));
        return "OpenGL ES 3.2 fake";
    }

    /// <inheritdoc />
    public int GlExtensionCount() => GlExtensions.Count;

    /// <inheritdoc />
    public string? GlExtension(int index) => GlExtensions[index];

    /// <inheritdoc />
    public uint GlError()
    {
        Calls.Add(nameof(GlError));
        return _glErrors.Count != 0 ? _glErrors.Dequeue() : 0;
    }

    /// <inheritdoc />
    public void Finish() => Calls.Add(nameof(Finish));

    /// <inheritdoc />
    public void Flush() => Calls.Add(nameof(Flush));

    /// <inheritdoc />
    public Handle? FenceSync()
    {
        Calls.Add(nameof(FenceSync));
        Handle fence = new GlSync(0x900 + _fencesMade++);
        _ = LiveFences.Add(fence);
        return fence;
    }

    /// <inheritdoc />
    public GlSyncWait ClientWaitSync(Handle sync, bool flushFirst, ulong timeoutNanoseconds)
    {
        Calls.Add(nameof(ClientWaitSync));
        return FencePoll;
    }

    /// <inheritdoc />
    public void DeleteSync(Handle sync)
    {
        Calls.Add(nameof(DeleteSync));
        _ = LiveFences.Remove(sync);
    }

    /// <inheritdoc />
    public uint CreateFramebuffer(uint texture)
    {
        Calls.Add(nameof(CreateFramebuffer));
        return 0x11;
    }

    /// <inheritdoc />
    public uint FramebufferStatus() => 0x8CD5;

    /// <inheritdoc />
    public void Clear(SKColor color) => Calls.Add(nameof(Clear));

    /// <inheritdoc />
    public void DeleteFramebuffer(uint framebuffer) => Calls.Add(nameof(DeleteFramebuffer));

    /// <inheritdoc />
    public SkiaCreation CreateSkia()
    {
        Calls.Add(nameof(CreateSkia));
        return Skia;
    }

    /// <inheritdoc />
    public void FlushSkia() => Calls.Add(nameof(FlushSkia));

    /// <inheritdoc />
    public void FlushSkiaAndWait()
    {
        Calls.Add(nameof(FlushSkiaAndWait));
        if (FlushAndWaitFailsAfter is { } remaining)
        {
            if (remaining == 0)
            {
                throw new InvalidOperationException("fake GPU flush failure");
            }

            FlushAndWaitFailsAfter = remaining - 1;
        }
    }

    /// <inheritdoc />
    public void ResetSkia() => Calls.Add(nameof(ResetSkia));

    /// <inheritdoc />
    public void AbandonSkia()
    {
        Calls.Add(nameof(AbandonSkia));
        IsSkiaAbandoned = true;
    }

    /// <inheritdoc />
    public SKSurface? CreateWindowTarget(int width, int height)
    {
        _windowTarget = Step(nameof(CreateWindowTarget)) ? Raster(width, height) : null;
        return _windowTarget;
    }

    /// <inheritdoc />
    public SKSurface? CreateSurface(int width, int height) =>
        Step(nameof(CreateSurface)) ? Raster(width, height) : null;

    /// <inheritdoc />
    public GpuTexture CreateTexture(int width, int height)
    {
        Calls.Add(nameof(CreateTexture));
        var texture = new GpuTexture(NextTexture, width, height);
        Textures.Add(texture);
        return texture;
    }

    /// <inheritdoc />
    public bool WrapOwnedTexture(GpuTexture texture)
    {
        ArgumentNullException.ThrowIfNull(texture);
        if (!Step(nameof(WrapOwnedTexture)))
        {
            return false;
        }

        texture.Surface = Raster(texture.Width, texture.Height);
        return true;
    }

    /// <inheritdoc />
    public bool WrapImportTexture(Handle import, GpuTexture texture)
    {
        ArgumentNullException.ThrowIfNull(texture);
        if (!Step(nameof(WrapImportTexture)))
        {
            return false;
        }

        texture.Surface = Raster(texture.Width, texture.Height);
        return true;
    }

    /// <inheritdoc />
    public GlSyncWait CopyToTexture(Handle import, uint source, GpuTexture target, ulong timeoutNanoseconds)
    {
        ArgumentNullException.ThrowIfNull(target);
        Calls.Add(nameof(CopyToTexture));
        LastCopyTimeout = timeoutNanoseconds;
        target.Surface?.Canvas.Clear(SKColors.Red);
        return CopyWait;
    }

    /// <inheritdoc />
    public void DeleteOwnedTexture(GpuTexture texture)
    {
        ArgumentNullException.ThrowIfNull(texture);
        Calls.Add(nameof(DeleteOwnedTexture));
        Deleted.Add(texture);
        texture.Surface?.Dispose();
        texture.Surface = null;
        texture.Name = 0;
    }

    /// <inheritdoc />
    public void BindImageImport() => Calls.Add(nameof(BindImageImport));

    /// <inheritdoc />
    public Handle? CreateDmaBufImage(int[] attributes)
    {
        Calls.Add(nameof(CreateDmaBufImage));
        LastAttributes = attributes;
        return Image;
    }

    /// <inheritdoc />
    public bool DestroyImage(Handle image) => Step(nameof(DestroyImage));

    /// <inheritdoc />
    public uint TextureFromImage(Handle image)
    {
        Calls.Add(nameof(TextureFromImage));
        return NextTexture;
    }

    /// <inheritdoc />
    public void DeleteTexture(uint texture) => Calls.Add(nameof(DeleteTexture));

    /// <inheritdoc />
    public SKImage? WrapTexture(uint texture, int width, int height)
    {
        if (!Step(nameof(WrapTexture)))
        {
            return null;
        }

        using SKSurface surface = Raster(width, height);
        surface.Canvas.Clear(SKColors.Red);
        return surface.Snapshot();
    }

    /// <inheritdoc />
    public void ReleaseSkia()
    {
        Calls.Add(nameof(ReleaseSkia));
        SkiaReleased = true;
    }

    /// <summary>Starts a GPU context, 64 by 48 pixels, on this fake and its window, on the layer <see cref="Begin"/> began.</summary>
    /// <returns>The started context.</returns>
    internal static LinuxGpuContext Open() => LinuxGpuContext.Create(64, 48);

    /// <summary>
    /// Opens the real Linux desktop window (64 x 48) on this GPU and puts it on the layer as the desktop window, with the
    /// browser's GPU copy timeout (browser.gpuCopyTimeoutSeconds) at 1 s.
    /// </summary>
    /// <param name="t">The layer <see cref="Begin"/> started.</param>
    /// <returns>The open window.</returns>
    internal static LinuxDesktopWindow OpenWindow(TestLayer t)
    {
        _ = t.Settings(s => s.Override(BrowserSettings.GpuCopyTimeout, TimeSpan.FromSeconds(1)));
        var window = new LinuxDesktopWindow();
        window.Open(64, 48, new CallbackFailures());
        t.Use(window).Use<IDesktopWindow>(window).Use<IWindowFrames>(window);
        return window;
    }

    /// <summary>Presents the orb at rest, filling the window, as the desktop presents a frame.</summary>
    /// <param name="window">The window.</param>
    /// <param name="seconds">The animation time.</param>
    internal static void Present(LinuxDesktopWindow window, double seconds) => Present(window, seconds, window.PixelSize);

    /// <summary>
    /// Presents the orb at rest in a composition of the given pixel size, shown in the window's drawable, as the desktop
    /// presents a frame. Each call draws with its own scene: a scene keeps its drawing buffers between draws, so one shared
    /// by tests running side by side is overrun.
    /// </summary>
    /// <param name="window">The window.</param>
    /// <param name="seconds">The animation time.</param>
    /// <param name="size">The composition's pixel size.</param>
    internal static void Present(LinuxDesktopWindow window, double seconds, SKSizeI size)
    {
        ArgumentNullException.ThrowIfNull(window);
        using OrbScene scene = OrbScene.Create((width, height) => SKSurface.Create(new SKImageInfo(width, height)));
        window.Present(seconds, new SceneLayout(scene, size, SKRect.Create(size.Width, size.Height), window.PixelSize, CenteredOrbSlot.In(size), null, null, default, OrbPose.AtRest(OrbLook.Idle)), toScreen: true);
    }

    /// <summary>
    /// Begins a test layer on which this fake is the GPU, <see cref="Window"/> the X11 display, and the real X11 window and its
    /// startup error scope run over it; anything else the code asks for fails by name, or is production's. On a layer that fails
    /// what it does not fake, the per-user data folder is faked too (<see cref="FakeUserDataFolder"/>): a test's settings
    /// override (<see cref="OpenWindow"/>) reads the settings.yaml provider below it to tell whether the read value changed.
    /// </summary>
    /// <param name="unfaked">What a service the test does not fake is.</param>
    /// <returns>The layer; dispose it when the test ends.</returns>
    internal TestLayer Begin(Unfaked unfaked = Unfaked.Fail)
    {
        TestLayer t = unfaked == Unfaked.Fail ? FakeUserDataFolder.Use(TestLookup.Begin(unfaked)) : TestLookup.Begin(unfaked);
        t.Use<IEglGraphics>(this);
        t.Use<IX11Display>(Window);
        t.Shared<IX11Window>(_ => new X11Window());
        return t;
    }

    /// <summary>Queues the GL errors the next <see cref="GlError"/> calls return (zero afterwards).</summary>
    /// <param name="errors">The errors.</param>
    internal void QueueGlErrors(params uint[] errors)
    {
        foreach (uint error in errors)
        {
            _glErrors.Enqueue(error);
        }
    }

    /// <summary>Records a step, after a step's own detail, under its plain name.</summary>
    /// <param name="name">The step name.</param>
    /// <returns>Whether the step succeeds.</returns>
    internal bool Step(string name)
    {
        Calls.Add(name);
        string plain = name.Split(':')[0];
        return !Failing.Contains(plain);
    }

    private static EglImportState Import(Handle import) =>
        import.TryValue<EglImportState>(out EglImportState? state) ? state : throw new ArgumentException("Not an import side this fake made.", nameof(import));

    private static SKSurface Raster(int width, int height) =>
        SKSurface.Create(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
}
