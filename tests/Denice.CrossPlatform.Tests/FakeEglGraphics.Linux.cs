// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Linux.Desktop;
using Denice.CrossPlatform.Linux.Hardware.Desktop;
using SkiaSharp;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// A Linux GPU with no GPU: every native step is recorded by name and succeeds unless the test makes it fail, CPU raster
/// Skia surfaces and images stand in for the GL ones, and GL errors are scripted, so the GPU context, owned-texture and
/// DMA-BUF import logic runs on any machine.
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

    /// <summary>Gets the textures created.</summary>
    internal List<FakeGpuTexture> Textures { get; } = [];

    /// <summary>Gets the attributes of the last DMA-BUF image request.</summary>
    internal int[]? LastAttributes { get; private set; }

    /// <summary>Gets a value indicating whether the Skia objects were released.</summary>
    internal bool Disposed { get; private set; }

    /// <summary>Gets the window the last <see cref="Open"/> created, if it got that far.</summary>
    internal FakeLinuxWindow? Window { get; private set; }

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
    public void DrawOrb(SKCanvas canvas, double seconds) => Calls.Add(nameof(DrawOrb));

    /// <inheritdoc />
    public IGpuTexture CreateTexture(int width, int height)
    {
        Calls.Add(nameof(CreateTexture));
        var texture = new FakeGpuTexture(this, NextTexture, width, height);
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
    public void Dispose()
    {
        Calls.Add(nameof(Dispose));
        Disposed = true;
    }

    /// <summary>Starts a GPU context on this fake and a fake window.</summary>
    /// <returns>The started context.</returns>
    internal LinuxGpuContext Open() => LinuxGpuContext.Create(this, visual => Window = new FakeLinuxWindow(visual));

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

    private static SKSurface Raster(int width, int height) =>
        SKSurface.Create(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
}
