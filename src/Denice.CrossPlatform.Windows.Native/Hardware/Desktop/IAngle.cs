// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Windows.Native.Hardware.Desktop;

/// <summary>
/// ANGLE's EGL and GLES entry points (<c>av_libglesv2</c>) as the compositor uses them, each one native step with its fixed
/// attribute list. Every EGL step returns its result (a handle of its own kind, null on failure, or whether it succeeded); the compositor
/// that holds the interface decides what a failure means, what to roll back and what to release, so that logic runs
/// against a fake on any machine.
/// </summary>
public interface IAngle
{
    /// <summary>Wraps a Direct3D 11 device as an EGL device (<c>EGL_D3D11_DEVICE_ANGLE</c>).</summary>
    /// <param name="d3dDevice">The native <c>ID3D11Device</c> pointer, a <see cref="Direct3DDevicePointer"/>.</param>
    /// <returns>The EGL device, an <see cref="AngleDevice"/>, or <see langword="null"/>.</returns>
    Handle? CreateDevice(Handle d3dDevice);

    /// <summary>Gets the display of an EGL device (<c>EGL_PLATFORM_DEVICE_EXT</c>), so ANGLE uses that device and no other.</summary>
    /// <param name="device">The EGL device.</param>
    /// <returns>The display, an <see cref="AngleDisplay"/>, or <see langword="null"/>.</returns>
    Handle? GetPlatformDisplay(Handle device);

    /// <summary>Initializes a display.</summary>
    /// <param name="display">The display.</param>
    /// <returns>Whether EGL succeeded (<c>EGL_TRUE</c>).</returns>
    bool Initialize(Handle display);

    /// <summary>Selects OpenGL ES as the current rendering API.</summary>
    /// <returns>Whether EGL succeeded (<c>EGL_TRUE</c>).</returns>
    bool BindGlesApi();

    /// <summary>Chooses one RGBA8, GLES3-renderable pbuffer and window configuration.</summary>
    /// <param name="display">The display.</param>
    /// <param name="config">The configuration, an <see cref="AngleConfig"/>, or <see langword="null"/> when none was returned.</param>
    /// <param name="count">The number of configurations returned.</param>
    /// <returns>Whether EGL succeeded (<c>EGL_TRUE</c>).</returns>
    bool ChooseConfig(Handle display, out Handle? config, out int count);

    /// <summary>Creates a GLES 3 context.</summary>
    /// <param name="display">The display.</param>
    /// <param name="config">The configuration.</param>
    /// <returns>The context, an <see cref="AngleContext"/>, or <see langword="null"/>.</returns>
    Handle? CreateContext(Handle display, Handle config);

    /// <summary>Creates the one-pixel pbuffer that makes the context current before a window exists.</summary>
    /// <param name="display">The display.</param>
    /// <param name="config">The configuration.</param>
    /// <returns>The surface, an <see cref="AngleSurface"/>, or <see langword="null"/>.</returns>
    Handle? CreatePbuffer(Handle display, Handle config);

    /// <summary>Creates a pbuffer surface over a Direct3D 11 texture (<c>EGL_D3D_TEXTURE_ANGLE</c>).</summary>
    /// <param name="display">The display.</param>
    /// <param name="config">The configuration.</param>
    /// <param name="texture">The native <c>ID3D11Texture2D</c> pointer, a <see cref="Direct3DTexturePointer"/>, which must outlive the surface.</param>
    /// <returns>The surface, an <see cref="AngleSurface"/>, or <see langword="null"/>.</returns>
    Handle? CreateTextureSurface(Handle display, Handle config, Handle texture);

    /// <summary>Makes a context current with one surface for drawing and reading.</summary>
    /// <param name="display">The display.</param>
    /// <param name="surface">The surface, or <see langword="null"/> to release the current surface.</param>
    /// <param name="context">The context, or <see langword="null"/> to release the current context.</param>
    /// <returns>Whether EGL succeeded (<c>EGL_TRUE</c>).</returns>
    bool MakeCurrent(Handle display, Handle? surface, Handle? context);

    /// <summary>Presents a window surface.</summary>
    /// <param name="display">The display.</param>
    /// <param name="surface">The window surface.</param>
    /// <returns>Whether EGL succeeded (<c>EGL_TRUE</c>).</returns>
    bool SwapBuffers(Handle display, Handle surface);

    /// <summary>Destroys a surface.</summary>
    /// <param name="display">The display.</param>
    /// <param name="surface">The surface.</param>
    /// <returns>Whether EGL succeeded (<c>EGL_TRUE</c>).</returns>
    bool DestroySurface(Handle display, Handle surface);

    /// <summary>Destroys a context.</summary>
    /// <param name="display">The display.</param>
    /// <param name="context">The context.</param>
    /// <returns>Whether EGL succeeded (<c>EGL_TRUE</c>).</returns>
    bool DestroyContext(Handle display, Handle context);

    /// <summary>Terminates a display.</summary>
    /// <param name="display">The display.</param>
    /// <returns>Whether EGL succeeded (<c>EGL_TRUE</c>).</returns>
    bool Terminate(Handle display);

    /// <summary>Releases an EGL device.</summary>
    /// <param name="device">The EGL device.</param>
    /// <returns>Whether EGL succeeded (<c>EGL_TRUE</c>).</returns>
    bool ReleaseDevice(Handle device);

    /// <summary>Gets the calling thread's last EGL error.</summary>
    /// <returns>The EGL error code.</returns>
    int GetError();

    /// <summary>Imports a Direct3D 11 texture as an EGL image (<c>EGL_D3D11_TEXTURE_ANGLE</c>).</summary>
    /// <param name="display">The display.</param>
    /// <param name="texture">The native <c>ID3D11Texture2D</c> pointer, a <see cref="Direct3DTexturePointer"/>.</param>
    /// <returns>The image, an <see cref="AngleImage"/>, or <see langword="null"/>.</returns>
    Handle? CreateTextureImage(Handle display, Handle texture);

    /// <summary>Destroys an EGL image.</summary>
    /// <param name="display">The display.</param>
    /// <param name="image">The image.</param>
    /// <returns>Whether EGL succeeded (<c>EGL_TRUE</c>).</returns>
    bool DestroyImage(Handle display, Handle image);

    /// <summary>Generates a GLES 2D texture with linear filtering and binds an EGL image as its storage.</summary>
    /// <param name="image">The EGL image.</param>
    /// <returns>The texture name; zero when none was generated.</returns>
    uint BindImageTexture(Handle image);

    /// <summary>Gets the current context's last GLES error.</summary>
    /// <returns>The GLES error code; zero for none.</returns>
    uint GlError();

    /// <summary>Waits until the current context has completed all GLES work.</summary>
    void Finish();

    /// <summary>Deletes a GLES texture.</summary>
    /// <param name="texture">The texture name.</param>
    void DeleteTexture(uint texture);

    /// <summary>Creates a window surface on a desktop window <see cref="IWin32Window.Open"/> opened.</summary>
    /// <param name="display">The display.</param>
    /// <param name="config">The configuration.</param>
    /// <param name="window">The window, which must outlive the surface.</param>
    /// <returns>The surface, an <see cref="AngleSurface"/>, or <see langword="null"/>.</returns>
    Handle? CreateWindowSurface(Handle display, Handle config, Handle window);

    /// <summary>Resolves a GLES or EGL entry point for the Skia GLES interface.</summary>
    /// <param name="name">The entry point name.</param>
    /// <returns>The entry point's address, or zero.</returns>
    internal nint GetProcAddress(string name);
}
