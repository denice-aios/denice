// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Windows.Hardware.Desktop;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// ANGLE with no GPU: every EGL step succeeds with a fresh fake handle unless a test names it in <see cref="Failing"/>, and
/// every call is recorded, so a test can assert the order of setup, what was rolled back and what was released.
/// </summary>
internal sealed class FakeAngle : IAngle
{
    private nint _nextHandle = 0x100;

    /// <summary>Gets the names of the steps that fail (return zero), such as <c>Initialize</c> or <c>Terminate</c>.</summary>
    internal HashSet<string> Failing { get; } = new(StringComparer.Ordinal);

    /// <summary>Gets or sets a value indicating whether making a window surface current fails.</summary>
    internal bool FailWindowCurrent { get; set; }

    /// <summary>Gets or sets a value indicating whether destroying a surface fails.</summary>
    internal bool FailDestroySurface { get; set; }

    /// <summary>Gets or sets the configurations <see cref="ChooseConfig"/> finds.</summary>
    internal int ConfigCount { get; set; } = 1;

    /// <summary>Gets or sets the EGL error reported after a failure.</summary>
    internal int Error { get; set; } = 0x300C;

    /// <summary>Gets or sets the texture name <see cref="BindImageTexture"/> generates.</summary>
    internal uint TextureName { get; set; } = 7;

    /// <summary>Gets or sets the GLES error reported after binding.</summary>
    internal uint GlErrorCode { get; set; }

    /// <summary>Gets the steps called, in order.</summary>
    internal List<string> Calls { get; } = [];

    /// <summary>Gets the native device pointer EGL was given.</summary>
    internal nint D3DDevice { get; private set; }

    /// <summary>Gets the bootstrap pbuffer.</summary>
    internal nint Pbuffer { get; private set; }

    /// <summary>Gets the window surfaces created, in order.</summary>
    internal List<nint> WindowSurfaces { get; } = [];

    /// <summary>Gets the HWNDs window surfaces were created on.</summary>
    internal List<nint> Windows { get; } = [];

    /// <summary>Gets the texture surfaces created, in order.</summary>
    internal List<nint> TextureSurfaces { get; } = [];

    /// <summary>Gets the native texture pointers texture surfaces were created over.</summary>
    internal List<nint> SurfaceTextures { get; } = [];

    /// <summary>Gets the surfaces made current, in order (zero for a release).</summary>
    internal List<nint> CurrentSurfaces { get; } = [];

    /// <summary>Gets the surfaces presented.</summary>
    internal List<nint> Presented { get; } = [];

    /// <summary>Gets the surfaces destroyed, in order.</summary>
    internal List<nint> DestroyedSurfaces { get; } = [];

    /// <summary>Gets the native texture pointers imported as images.</summary>
    internal List<nint> ImportedTextures { get; } = [];

    /// <summary>Gets the images created.</summary>
    internal List<nint> Images { get; } = [];

    /// <summary>Gets the images destroyed.</summary>
    internal List<nint> DestroyedImages { get; } = [];

    /// <summary>Gets the GLES textures deleted.</summary>
    internal List<uint> DeletedTextures { get; } = [];

    /// <summary>Gets the number of <c>glFinish</c> calls.</summary>
    internal int Finishes { get; private set; }

    /// <inheritdoc />
    public nint CreateDevice(nint d3dDevice)
    {
        D3DDevice = d3dDevice;
        return Handle(nameof(CreateDevice));
    }

    /// <inheritdoc />
    public nint GetPlatformDisplay(nint device) => Handle(nameof(GetPlatformDisplay));

    /// <inheritdoc />
    public bool Initialize(nint display) => Result(nameof(Initialize));

    /// <inheritdoc />
    public bool BindGlesApi() => Result(nameof(BindGlesApi));

    /// <inheritdoc />
    public bool ChooseConfig(nint display, out nint config, out int count)
    {
        config = 0xC0;
        count = ConfigCount;
        return Result(nameof(ChooseConfig));
    }

    /// <inheritdoc />
    public nint CreateContext(nint display, nint config) => Handle(nameof(CreateContext));

    /// <inheritdoc />
    public nint CreatePbuffer(nint display, nint config) => Pbuffer = Handle(nameof(CreatePbuffer));

    /// <inheritdoc />
    public nint CreateWindowSurface(nint display, nint config, nint window)
    {
        Windows.Add(window);
        nint surface = Handle(nameof(CreateWindowSurface));
        if (surface != 0)
        {
            WindowSurfaces.Add(surface);
        }

        return surface;
    }

    /// <inheritdoc />
    public nint CreateTextureSurface(nint display, nint config, nint texture)
    {
        SurfaceTextures.Add(texture);
        nint surface = Handle(nameof(CreateTextureSurface));
        if (surface != 0)
        {
            TextureSurfaces.Add(surface);
        }

        return surface;
    }

    /// <inheritdoc />
    public bool MakeCurrent(nint display, nint surface, nint context)
    {
        CurrentSurfaces.Add(surface);
        return !(FailWindowCurrent && WindowSurfaces.Contains(surface)) && Result(nameof(MakeCurrent));
    }

    /// <inheritdoc />
    public bool SwapBuffers(nint display, nint surface)
    {
        Presented.Add(surface);
        return Result(nameof(SwapBuffers));
    }

    /// <inheritdoc />
    public bool DestroySurface(nint display, nint surface)
    {
        DestroyedSurfaces.Add(surface);
        Calls.Add(nameof(DestroySurface));
        return !FailDestroySurface;
    }

    /// <inheritdoc />
    public bool DestroyContext(nint display, nint context) => Result(nameof(DestroyContext));

    /// <inheritdoc />
    public bool Terminate(nint display) => Result(nameof(Terminate));

    /// <inheritdoc />
    public bool ReleaseDevice(nint device) => Result(nameof(ReleaseDevice));

    /// <inheritdoc />
    public int GetError() => Error;

    /// <inheritdoc />
    public nint GetProcAddress(string name) => 0;

    /// <inheritdoc />
    public nint CreateTextureImage(nint display, nint texture)
    {
        ImportedTextures.Add(texture);
        nint image = Handle(nameof(CreateTextureImage));
        if (image != 0)
        {
            Images.Add(image);
        }

        return image;
    }

    /// <inheritdoc />
    public bool DestroyImage(nint display, nint image)
    {
        DestroyedImages.Add(image);
        return Result(nameof(DestroyImage));
    }

    /// <inheritdoc />
    public uint BindImageTexture(nint image) => TextureName;

    /// <inheritdoc />
    public uint GlError() => GlErrorCode;

    /// <inheritdoc />
    public void Finish() => Finishes++;

    /// <inheritdoc />
    public void DeleteTexture(uint texture) => DeletedTextures.Add(texture);

    private nint Handle(string step)
    {
        Calls.Add(step);
        return Failing.Contains(step) ? 0 : ++_nextHandle;
    }

    private bool Result(string step)
    {
        Calls.Add(step);
        return !Failing.Contains(step);
    }
}
