// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Windows.Hardware.Desktop;

/// <summary>
/// ANGLE's EGL and GLES entry points (<c>av_libglesv2</c>) as the compositor uses them, each one native step with its fixed
/// attribute list. Every EGL step returns its result (a handle, zero on failure, or whether it succeeded); the compositor
/// that holds the interface decides what a failure means, what to roll back and what to release, so that logic runs
/// against a fake on any machine.
/// </summary>
internal interface IAngle
{
    /// <summary>Wraps a Direct3D 11 device as an EGL device (<c>EGL_D3D11_DEVICE_ANGLE</c>).</summary>
    /// <param name="d3dDevice">The native <c>ID3D11Device</c> pointer.</param>
    /// <returns>The EGL device, or zero.</returns>
    nint CreateDevice(nint d3dDevice);

    /// <summary>Gets the display of an EGL device (<c>EGL_PLATFORM_DEVICE_EXT</c>), so ANGLE uses that device and no other.</summary>
    /// <param name="device">The EGL device.</param>
    /// <returns>The display, or zero.</returns>
    nint GetPlatformDisplay(nint device);

    /// <summary>Initializes a display.</summary>
    /// <param name="display">The display.</param>
    /// <returns>Whether EGL succeeded (<c>EGL_TRUE</c>).</returns>
    bool Initialize(nint display);

    /// <summary>Selects OpenGL ES as the current rendering API.</summary>
    /// <returns>Whether EGL succeeded (<c>EGL_TRUE</c>).</returns>
    bool BindGlesApi();

    /// <summary>Chooses one RGBA8, GLES3-renderable pbuffer and window configuration.</summary>
    /// <param name="display">The display.</param>
    /// <param name="config">The configuration.</param>
    /// <param name="count">The number of configurations returned.</param>
    /// <returns>Whether EGL succeeded (<c>EGL_TRUE</c>).</returns>
    bool ChooseConfig(nint display, out nint config, out int count);

    /// <summary>Creates a GLES 3 context.</summary>
    /// <param name="display">The display.</param>
    /// <param name="config">The configuration.</param>
    /// <returns>The context, or zero.</returns>
    nint CreateContext(nint display, nint config);

    /// <summary>Creates the one-pixel pbuffer that makes the context current before a window exists.</summary>
    /// <param name="display">The display.</param>
    /// <param name="config">The configuration.</param>
    /// <returns>The surface, or zero.</returns>
    nint CreatePbuffer(nint display, nint config);

    /// <summary>Creates a window surface on a borrowed HWND.</summary>
    /// <param name="display">The display.</param>
    /// <param name="config">The configuration.</param>
    /// <param name="window">The HWND, which must outlive the surface.</param>
    /// <returns>The surface, or zero.</returns>
    nint CreateWindowSurface(nint display, nint config, nint window);

    /// <summary>Creates a pbuffer surface over a Direct3D 11 texture (<c>EGL_D3D_TEXTURE_ANGLE</c>).</summary>
    /// <param name="display">The display.</param>
    /// <param name="config">The configuration.</param>
    /// <param name="texture">The native <c>ID3D11Texture2D</c> pointer, which must outlive the surface.</param>
    /// <returns>The surface, or zero.</returns>
    nint CreateTextureSurface(nint display, nint config, nint texture);

    /// <summary>Makes a context current with one surface for drawing and reading.</summary>
    /// <param name="display">The display.</param>
    /// <param name="surface">The surface, or zero to release the current surface.</param>
    /// <param name="context">The context, or zero to release the current context.</param>
    /// <returns>Whether EGL succeeded (<c>EGL_TRUE</c>).</returns>
    bool MakeCurrent(nint display, nint surface, nint context);

    /// <summary>Presents a window surface.</summary>
    /// <param name="display">The display.</param>
    /// <param name="surface">The window surface.</param>
    /// <returns>Whether EGL succeeded (<c>EGL_TRUE</c>).</returns>
    bool SwapBuffers(nint display, nint surface);

    /// <summary>Destroys a surface.</summary>
    /// <param name="display">The display.</param>
    /// <param name="surface">The surface.</param>
    /// <returns>Whether EGL succeeded (<c>EGL_TRUE</c>).</returns>
    bool DestroySurface(nint display, nint surface);

    /// <summary>Destroys a context.</summary>
    /// <param name="display">The display.</param>
    /// <param name="context">The context.</param>
    /// <returns>Whether EGL succeeded (<c>EGL_TRUE</c>).</returns>
    bool DestroyContext(nint display, nint context);

    /// <summary>Terminates a display.</summary>
    /// <param name="display">The display.</param>
    /// <returns>Whether EGL succeeded (<c>EGL_TRUE</c>).</returns>
    bool Terminate(nint display);

    /// <summary>Releases an EGL device.</summary>
    /// <param name="device">The EGL device.</param>
    /// <returns>Whether EGL succeeded (<c>EGL_TRUE</c>).</returns>
    bool ReleaseDevice(nint device);

    /// <summary>Gets the calling thread's last EGL error.</summary>
    /// <returns>The EGL error code.</returns>
    int GetError();

    /// <summary>Resolves a GLES or EGL entry point for the Skia GLES interface.</summary>
    /// <param name="name">The entry point name.</param>
    /// <returns>The entry point's address, or zero.</returns>
    nint GetProcAddress(string name);

    /// <summary>Imports a Direct3D 11 texture as an EGL image (<c>EGL_D3D11_TEXTURE_ANGLE</c>).</summary>
    /// <param name="display">The display.</param>
    /// <param name="texture">The native <c>ID3D11Texture2D</c> pointer.</param>
    /// <returns>The image, or zero.</returns>
    nint CreateTextureImage(nint display, nint texture);

    /// <summary>Destroys an EGL image.</summary>
    /// <param name="display">The display.</param>
    /// <param name="image">The image.</param>
    /// <returns>Whether EGL succeeded (<c>EGL_TRUE</c>).</returns>
    bool DestroyImage(nint display, nint image);

    /// <summary>Generates a GLES 2D texture with linear filtering and binds an EGL image as its storage.</summary>
    /// <param name="image">The EGL image.</param>
    /// <returns>The texture name; zero when none was generated.</returns>
    uint BindImageTexture(nint image);

    /// <summary>Gets the current context's last GLES error.</summary>
    /// <returns>The GLES error code; zero for none.</returns>
    uint GlError();

    /// <summary>Waits until the current context has completed all GLES work.</summary>
    void Finish();

    /// <summary>Deletes a GLES texture.</summary>
    /// <param name="texture">The texture name.</param>
    void DeleteTexture(uint texture);
}
