// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.CrossPlatform.Windows.Native;
using Denice.CrossPlatform.Windows.Native.Hardware.Desktop;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// ANGLE with no GPU: every EGL step succeeds with a fresh fake handle unless a test names it in <see cref="Failing"/>, and
/// every call is recorded, so a test can assert the order of setup, what was rolled back and what was released.
/// </summary>
internal sealed class FakeAngle : IAngle
{
    private nint _nextHandle = 0x100;

    /// <summary>Gets the names of the steps that fail (return null or false), such as <c>Initialize</c> or <c>Terminate</c>.</summary>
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
    public Handle? CreateDevice(Handle d3dDevice)
    {
        D3DDevice = Pointer(d3dDevice);
        return Make(nameof(CreateDevice), value => new AngleDevice(value));
    }

    /// <inheritdoc />
    public Handle? GetPlatformDisplay(Handle device) => Make(nameof(GetPlatformDisplay), value => new AngleDisplay(value));

    /// <inheritdoc />
    public bool Initialize(Handle display) => Result(nameof(Initialize));

    /// <inheritdoc />
    public bool BindGlesApi() => Result(nameof(BindGlesApi));

    /// <inheritdoc />
    public bool ChooseConfig(Handle display, out Handle? config, out int count)
    {
        config = new AngleConfig(0xC0);
        count = ConfigCount;
        return Result(nameof(ChooseConfig));
    }

    /// <inheritdoc />
    public Handle? CreateContext(Handle display, Handle config) => Make(nameof(CreateContext), value => new AngleContext(value));

    /// <inheritdoc />
    public Handle? CreatePbuffer(Handle display, Handle config)
    {
        Handle? surface = Make(nameof(CreatePbuffer), value => new AngleSurface(value));
        Pbuffer = Pointer(surface);
        return surface;
    }

    /// <inheritdoc />
    public Handle? CreateWindowSurface(Handle display, Handle config, Handle window)
    {
        Windows.Add(window.TryValue<Win32WindowState>(out Win32WindowState? state) ? state.Window : 0);
        Handle? surface = Make(nameof(CreateWindowSurface), value => new AngleSurface(value));
        if (surface is not null)
        {
            WindowSurfaces.Add(Pointer(surface));
        }

        return surface;
    }

    /// <inheritdoc />
    public Handle? CreateTextureSurface(Handle display, Handle config, Handle texture)
    {
        SurfaceTextures.Add(Pointer(texture));
        Handle? surface = Make(nameof(CreateTextureSurface), value => new AngleSurface(value));
        if (surface is not null)
        {
            TextureSurfaces.Add(Pointer(surface));
        }

        return surface;
    }

    /// <inheritdoc />
    public bool MakeCurrent(Handle display, Handle? surface, Handle? context)
    {
        CurrentSurfaces.Add(Pointer(surface));
        return !(FailWindowCurrent && WindowSurfaces.Contains(Pointer(surface))) && Result(nameof(MakeCurrent));
    }

    /// <inheritdoc />
    public bool SwapBuffers(Handle display, Handle surface)
    {
        Presented.Add(Pointer(surface));
        return Result(nameof(SwapBuffers));
    }

    /// <inheritdoc />
    public bool DestroySurface(Handle display, Handle surface)
    {
        DestroyedSurfaces.Add(Pointer(surface));
        Calls.Add(nameof(DestroySurface));
        return !FailDestroySurface;
    }

    /// <inheritdoc />
    public bool DestroyContext(Handle display, Handle context) => Result(nameof(DestroyContext));

    /// <inheritdoc />
    public bool Terminate(Handle display) => Result(nameof(Terminate));

    /// <inheritdoc />
    public bool ReleaseDevice(Handle device) => Result(nameof(ReleaseDevice));

    /// <inheritdoc />
    public int GetError() => Error;

    /// <inheritdoc />
    public nint GetProcAddress(string name) => 0;

    /// <inheritdoc />
    public Handle? CreateTextureImage(Handle display, Handle texture)
    {
        ImportedTextures.Add(Pointer(texture));
        Handle? image = Make(nameof(CreateTextureImage), value => new AngleImage(value));
        if (image is not null)
        {
            Images.Add(Pointer(image));
        }

        return image;
    }

    /// <inheritdoc />
    public bool DestroyImage(Handle display, Handle image)
    {
        DestroyedImages.Add(Pointer(image));
        return Result(nameof(DestroyImage));
    }

    /// <inheritdoc />
    public uint BindImageTexture(Handle image) => TextureName;

    /// <inheritdoc />
    public uint GlError() => GlErrorCode;

    /// <inheritdoc />
    public void Finish() => Finishes++;

    /// <inheritdoc />
    public void DeleteTexture(uint texture) => DeletedTextures.Add(texture);

    private static nint Pointer(Handle? handle) => handle is not null && handle.TryValue(out nint pointer) ? pointer : 0;

    private Handle? Make(string step, Func<nint, Handle> kind)
    {
        Calls.Add(step);
        return Failing.Contains(step) ? null : kind(++_nextHandle);
    }

    private bool Result(string step)
    {
        Calls.Add(step);
        return !Failing.Contains(step);
    }
}
