// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Failures;
using Denice.CrossPlatform.Linux.Desktop;
using Denice.CrossPlatform.Linux.Hardware.Desktop;
using Denice.CrossPlatform.Linux.Native;
using Denice.TestHelpers;
using SkiaSharp;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// A Linux GPU with no GPU: every native step is recorded by name and succeeds unless the test makes it fail, CPU raster
/// Skia surfaces and images stand in for the GL ones, and GL errors are scripted, so the GPU context, owned-texture and
/// DMA-BUF import logic runs on any machine. <see cref="Begin"/> puts it, its X11 display (<see cref="Window"/>) and the
/// real X11 startup error scope on a test layer; <see cref="Open"/> starts a GPU context on them.
/// </summary>
internal sealed class FakeEglGraphics : IEglGraphics
{
    private readonly Queue<uint> _glErrors = new();

    /// <inheritdoc />
    public nint Display { get; private set; }

    /// <inheritdoc />
    public nint NativeContext { get; private set; }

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
    internal string Extensions { get; set; } = "EGL_KHR_image_base EGL_EXT_image_dma_buf_import EGL_EXT_image_dma_buf_import_modifiers";

    /// <summary>Gets the GLES extension names.</summary>
    internal List<string> GlExtensions { get; } = ["GL_EXT_texture_storage", "GL_OES_EGL_image"];

    /// <summary>Gets or sets the configuration count ChooseConfig returns.</summary>
    internal int ConfigCount { get; set; } = 1;

    /// <summary>Gets or sets the X11 visual ReadVisual returns.</summary>
    internal int Visual { get; set; } = 0x21;

    /// <summary>Gets or sets the GL renderer.</summary>
    internal string Renderer { get; set; } = "Tesla T4/PCIe/SSE2";

    /// <summary>Gets or sets what CreateSkia reports.</summary>
    internal SkiaCreation Skia { get; set; } = SkiaCreation.Ready;

    /// <summary>Gets or sets the texture name CreateTexture and TextureFromImage generate.</summary>
    internal uint NextTexture { get; set; } = 7;

    /// <summary>Gets or sets the image CreateDmaBufImage returns.</summary>
    internal nint Image { get; set; } = 0x1000;

    /// <summary>Gets or sets a failure thrown from the next FlushSkiaAndWait calls once this many have succeeded.</summary>
    internal int? FlushAndWaitFailsAfter { get; set; }

    /// <summary>Gets the textures created; a texture whose name went back to zero was deleted.</summary>
    internal List<GpuTexture> Textures { get; } = [];

    /// <summary>Gets the attributes of the last DMA-BUF image request.</summary>
    internal int[]? LastAttributes { get; private set; }

    /// <summary>Gets a value indicating whether the Skia objects were released.</summary>
    internal bool SkiaReleased { get; private set; }

    /// <summary>Gets the X11 display the window is created on; <see cref="FakeLinuxWindow.Visual"/> is null until it is.</summary>
    internal FakeLinuxWindow Window { get; } = new();

    /// <inheritdoc />
    public bool OpenDisplay(nint x11Display)
    {
        bool success = Step(nameof(OpenDisplay));
        Display = success ? 0x500 : 0;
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
    public bool CreateContext()
    {
        bool success = Step(nameof(CreateContext));
        NativeContext = success ? 0x600 : 0;
        return success;
    }

    /// <inheritdoc />
    public bool CreateWindowSurface(nuint window) => Step(nameof(CreateWindowSurface) + ":" + window);

    /// <inheritdoc />
    public bool MakeCurrent() => Step(nameof(MakeCurrent));

    /// <inheritdoc />
    public bool ReleaseCurrent() => Step(nameof(ReleaseCurrent));

    /// <inheritdoc />
    public bool SwapBuffers() => Step(nameof(SwapBuffers));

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
    public SKSurface? CreateWindowTarget(int width, int height) =>
        Step(nameof(CreateWindowTarget)) ? Raster(width, height) : null;

    /// <inheritdoc />
    public SKSurface? CreateSurface(int width, int height) =>
        Step(nameof(CreateSurface)) ? Raster(width, height) : null;

    /// <inheritdoc />
    public GpuTexture CreateTexture(int width, int height)
    {
        Calls.Add(nameof(CreateTexture));

        // The real texture over GLES functions that record their steps. Skia's GPU context needs a GPU, so there is none
        // here: wrapping the texture for drawing is not reachable on a machine without one.
        GpuTexture texture = GpuTexture.Allocate(Gles(), null!, width, height);
        Textures.Add(texture);
        return texture;
    }

    /// <inheritdoc />
    public void BindImageImport() => Calls.Add(nameof(BindImageImport));

    /// <inheritdoc />
    public nint CreateDmaBufImage(int[] attributes)
    {
        Calls.Add(nameof(CreateDmaBufImage));
        LastAttributes = attributes;
        return Image;
    }

    /// <inheritdoc />
    public bool DestroyImage(nint image) => Step(nameof(DestroyImage));

    /// <inheritdoc />
    public uint TextureFromImage(nint image)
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

    /// <summary>
    /// Begins a test layer on which this fake is the GPU, <see cref="Window"/> the X11 display, and the real X11 startup
    /// error scope runs over it; anything else the code asks for fails by name.
    /// </summary>
    /// <returns>The layer; dispose it when the test ends.</returns>
    internal TestLayer Begin()
    {
        TestLayer t = TestLookup.Begin(Unfaked.Fail);
        t.Use<IEglGraphics>(this);
        t.Use<IX11Display>(Window);
        t.Shared<IX11StartupErrors>(_ => new X11StartupErrors());
        return t;
    }

    /// <summary>Starts a GPU context, 64 by 48 pixels, on this fake and its window, on the layer <see cref="Begin"/> began.</summary>
    /// <returns>The started context.</returns>
    internal LinuxGpuContext Open() => LinuxGpuContext.Create(64, 48, new CallbackFailures());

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

    // GLES functions that hand out NextTexture and record the texture's deletion.
    private GlesFunctions Gles() => new(
        _ => 0,
        () => 0,
        (int _, out uint texture) => texture = NextTexture,
        (int _, in uint _) => Calls.Add("DeleteOwnedTexture"),
        (_, _) => { },
        (_, _, _) => { },
        () => { },
        (uint _, out int value) => value = 0,
        (_, _) => 0,
        (_, _, _, _, _) => { });

    private static SKSurface Raster(int width, int height) =>
        SKSurface.Create(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
}
