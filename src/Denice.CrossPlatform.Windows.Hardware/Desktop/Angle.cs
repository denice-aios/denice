// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Windows.Hardware.Desktop;

/// <summary>
/// The owned <see cref="IAngle"/> adapter: the single owner of the EGL and GLES constants and attribute lists the
/// compositor passes to ANGLE. It holds no state. It is <c>internal</c> with a <c>private</c> constructor and handed out only
/// as its interface.
/// </summary>
internal sealed class Angle : IAngle
{
    private const int EglD3D11DeviceAngle = 0x33A1;
    private const int EglPlatformDeviceExt = 0x313F;
    private const int EglOpenGlEsApi = 0x30A0;
    private const uint EglD3DTextureAngle = 0x33A3;

    // EGL_D3D11_TEXTURE_ANGLE (EGL_ANGLE_image_d3d11_texture). EGL_D3D_TEXTURE_ANGLE (0x33A3) is only a pbuffer
    // client-buffer type; eglCreateImageKHR rejects it with EGL_BAD_PARAMETER (run 45906718383).
    private const uint EglD3D11TextureAngle = 0x3484;
    private const uint GlTexture2D = 0x0DE1;
    private const uint GlTextureMinFilter = 0x2801;
    private const uint GlTextureMagFilter = 0x2800;
    private const int GlLinear = 0x2601;
    private const int EglNone = 0x3038;

    // The compositor uses RGBA textures on the GPU: red, green, blue and alpha 8, pbuffer and window surfaces, GLES3.
    private static readonly int[] ConfigAttributes = [0x3024, 8, 0x3023, 8, 0x3022, 8, 0x3021, 8, 0x3033, 5, 0x3040, 0x40, EglNone];
    private static readonly int[] ContextAttributes = [0x3098, 3, EglNone];
    private static readonly int[] PbufferAttributes = [0x3057, 1, 0x3056, 1, EglNone];
    private static readonly int[] NoAttributes = [EglNone];

    // Private constructor (Wall 1): only this class's own factory constructs it.
    private Angle()
    {
    }

    /// <inheritdoc />
    public nint CreateDevice(nint d3dDevice) => AngleNative.CreateDevice(EglD3D11DeviceAngle, d3dDevice, 0);

    /// <inheritdoc />
    public nint GetPlatformDisplay(nint device) => AngleNative.GetPlatformDisplay(EglPlatformDeviceExt, device, 0);

    /// <inheritdoc />
    public int Initialize(nint display) => AngleNative.Initialize(display, out _, out _);

    /// <inheritdoc />
    public int BindGlesApi() => AngleNative.BindApi(EglOpenGlEsApi);

    /// <inheritdoc />
    public int ChooseConfig(nint display, out nint config, out int count) => AngleNative.ChooseConfig(display, ConfigAttributes, out config, 1, out count);

    /// <inheritdoc />
    public nint CreateContext(nint display, nint config) => AngleNative.CreateContext(display, config, 0, ContextAttributes);

    /// <inheritdoc />
    public nint CreatePbuffer(nint display, nint config) => AngleNative.CreatePbuffer(display, config, PbufferAttributes);

    /// <inheritdoc />
    public nint CreateWindowSurface(nint display, nint config, nint window) => AngleNative.CreateWindowSurface(display, config, window, NoAttributes);

    /// <inheritdoc />
    public nint CreateTextureSurface(nint display, nint config, nint texture) => AngleNative.CreateTextureSurface(display, EglD3DTextureAngle, texture, config, NoAttributes);

    /// <inheritdoc />
    public int MakeCurrent(nint display, nint surface, nint context) => AngleNative.MakeCurrent(display, surface, surface, context);

    /// <inheritdoc />
    public int SwapBuffers(nint display, nint surface) => AngleNative.SwapBuffers(display, surface);

    /// <inheritdoc />
    public int DestroySurface(nint display, nint surface) => AngleNative.DestroySurface(display, surface);

    /// <inheritdoc />
    public int DestroyContext(nint display, nint context) => AngleNative.DestroyContext(display, context);

    /// <inheritdoc />
    public int Terminate(nint display) => AngleNative.Terminate(display);

    /// <inheritdoc />
    public int ReleaseDevice(nint device) => AngleNative.ReleaseDevice(device);

    /// <inheritdoc />
    public int GetError() => AngleNative.GetError();

    /// <inheritdoc />
    public nint CreateTextureImage(nint display, nint texture) => AngleNative.CreateImage(display, 0, EglD3D11TextureAngle, texture, NoAttributes);

    /// <inheritdoc />
    public int DestroyImage(nint display, nint image) => AngleNative.DestroyImage(display, image);

    /// <inheritdoc />
    public uint BindImageTexture(nint image)
    {
        AngleNative.GenerateTexture(1, out uint name);
        AngleNative.BindTexture(GlTexture2D, name);
        AngleNative.TextureParameter(GlTexture2D, GlTextureMinFilter, GlLinear);
        AngleNative.TextureParameter(GlTexture2D, GlTextureMagFilter, GlLinear);
        AngleNative.BindImage(GlTexture2D, image);
        return name;
    }

    /// <inheritdoc />
    public uint GlError() => AngleNative.GlError();

    /// <inheritdoc />
    public void Finish() => AngleNative.Finish();

    /// <inheritdoc />
    public void DeleteTexture(uint texture) => AngleNative.DeleteTexture(1, in texture);

    /// <summary>Gets ANGLE's entry points.</summary>
    /// <returns>The entry points, as their interface.</returns>
    internal static IAngle Create() => new Angle();
}
