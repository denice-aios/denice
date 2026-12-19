// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using SkiaSharp;

namespace Denice.CrossPlatform.Linux.Native.Hardware.Desktop;

/// <summary>
/// The Linux GPU: one EGL display, configuration, GLES3 context and window surface on an X11 connection, the import side (a
/// second GLES3 context sharing the window context's objects, with a Skia GL context of its own: an <see cref="EglImport"/>), the GLES
/// functions resolved through EGL, the EGL DMA-BUF image import, and the Skia GL context on that
/// context. It is the only way the desktop reaches EGL, GLES or the Skia GPU context. Each member is one native step that
/// reports its native outcome; the desktop that holds the interface owns every decision (what to require, the renderer
/// check, error wording, teardown order), so that logic runs against a fake on any machine.
/// </summary>
/// <remarks>
/// <see cref="ReleaseSkia"/> releases the Skia objects only. The EGL handles are released by
/// the explicit teardown steps (<see cref="ReleaseCurrent"/>, <see cref="DestroySurface"/>, <see cref="DestroyContext"/>,
/// <see cref="Terminate"/>), which stay callable after it, in the order the owner chooses.
/// </remarks>
public interface IEglGraphics
{
    /// <summary>Gets the EGL display, or <see langword="null"/> before <see cref="OpenDisplay"/> succeeds.</summary>
    Handle? Display { get; }

    /// <summary>Gets the EGL context, or <see langword="null"/> before <see cref="CreateContext"/> succeeds.</summary>
    Handle? NativeContext { get; }

    /// <summary>Gets the most recent EGL error code (eglGetError).</summary>
    int LastError { get; }

    /// <summary>Gets the client EGL version string (EGL_NO_DISPLAY) read when the GLES functions were bound, or empty.</summary>
    string ClientVersion { get; }

    /// <summary>Gets the client EGL extension string (EGL_NO_DISPLAY) read when the GLES functions were bound, or empty.</summary>
    string ClientExtensions { get; }

    /// <summary>Gets a value indicating whether the Skia context was abandoned after a failed flush.</summary>
    bool IsSkiaAbandoned { get; }

    /// <summary>Initializes the display (eglInitialize).</summary>
    /// <returns>Whether initialization succeeded.</returns>
    bool Initialize();

    /// <summary>Reads the display's EGL_EXTENSIONS string.</summary>
    /// <returns>The extension list, or empty.</returns>
    string QueryExtensions();

    /// <summary>
    /// Resolves the GLES functions through eglGetProcAddress, once per process; throws <see cref="NotSupportedException"/>
    /// naming the EGL requirement when EGL does not guarantee them.
    /// </summary>
    /// <param name="displayExtensions">The display's EGL_EXTENSIONS string.</param>
    void BindGles(string displayExtensions);

    /// <summary>Selects the GLES client API (eglBindAPI).</summary>
    /// <returns>Whether the API was selected.</returns>
    bool SelectGles();

    /// <summary>Chooses an RGBA8 GLES3 window configuration (eglChooseConfig).</summary>
    /// <param name="count">The number of configurations returned.</param>
    /// <returns>Whether the call succeeded.</returns>
    bool ChooseConfig(out int count);

    /// <summary>Reads the chosen configuration's X11 visual (EGL_NATIVE_VISUAL_ID).</summary>
    /// <param name="visual">The visual id.</param>
    /// <returns>Whether the call succeeded.</returns>
    bool ReadVisual(out int visual);

    /// <summary>Reads the chosen configuration's surface types (EGL_SURFACE_TYPE: window 0x4, pbuffer 0x1).</summary>
    /// <param name="surfaceTypes">The surface type bits.</param>
    /// <returns>Whether the call succeeded.</returns>
    bool ReadSurfaceTypes(out int surfaceTypes);

    /// <summary>Creates the GLES3 context on the chosen configuration.</summary>
    /// <returns>Whether EGL returned a context.</returns>
    bool CreateContext();

    /// <summary>
    /// Creates the import context: a second GLES3 context on the chosen configuration in the window context's share group
    /// (share_context is the window context), so textures and sync objects are visible to both.
    /// </summary>
    /// <returns>The import side, or <see langword="null"/> when EGL created no context.</returns>
    Handle? CreateImportContext();

    /// <summary>Creates a 1x1 pbuffer for the import context, for a display without EGL_KHR_surfaceless_context.</summary>
    /// <param name="import">The import side <see cref="CreateImportContext"/> made.</param>
    /// <returns>Whether EGL returned a surface.</returns>
    bool CreateImportPbuffer(Handle import);

    /// <summary>
    /// Makes the import context current on this thread: on its pbuffer when <see cref="CreateImportPbuffer"/> made one,
    /// otherwise with no surface (which needs EGL_KHR_surfaceless_context on the display).
    /// </summary>
    /// <param name="import">The import side <see cref="CreateImportContext"/> made.</param>
    /// <returns>Whether the call succeeded.</returns>
    bool MakeImportCurrent(Handle import);

    /// <summary>Creates the import side's own Skia GL interface and context on the current import context.</summary>
    /// <param name="import">The import side <see cref="CreateImportContext"/> made.</param>
    /// <returns>What Skia could create.</returns>
    SkiaCreation CreateImportSkia(Handle import);

    /// <summary>Releases the import side's Skia GL context and interface; later calls do nothing. The EGL handles stay.</summary>
    /// <param name="import">The import side <see cref="CreateImportContext"/> made.</param>
    void ReleaseImportSkia(Handle import);

    /// <summary>Destroys the import context's pbuffer; call it only when <see cref="CreateImportPbuffer"/> succeeded.</summary>
    /// <param name="import">The import side <see cref="CreateImportContext"/> made.</param>
    /// <returns>Whether the call succeeded.</returns>
    bool DestroyImportPbuffer(Handle import);

    /// <summary>Destroys the import context; the import side holds no context afterwards.</summary>
    /// <param name="import">The import side <see cref="CreateImportContext"/> made.</param>
    /// <returns>Whether the call succeeded.</returns>
    bool DestroyImportContext(Handle import);

    /// <summary>Makes the window context and surface current on this thread.</summary>
    /// <returns>Whether the call succeeded.</returns>
    bool MakeCurrent();

    /// <summary>Releases this thread's current context, the window's or the import one.</summary>
    /// <returns>Whether the call succeeded.</returns>
    bool ReleaseCurrent();

    /// <summary>Presents the window surface (eglSwapBuffers).</summary>
    /// <returns>Whether the call succeeded.</returns>
    bool SwapBuffers();

    /// <summary>Destroys the window surface.</summary>
    /// <returns>Whether the call succeeded.</returns>
    bool DestroySurface();

    /// <summary>Destroys the context.</summary>
    /// <returns>Whether the call succeeded.</returns>
    bool DestroyContext();

    /// <summary>Terminates the display.</summary>
    /// <returns>Whether the call succeeded.</returns>
    bool Terminate();

    /// <summary>Reads the GL renderer string (GL_RENDERER).</summary>
    /// <returns>The renderer, or empty.</returns>
    string ReadRenderer();

    /// <summary>Reads the GL version string (GL_VERSION), which names the driver version.</summary>
    /// <returns>The version, or empty.</returns>
    string ReadVersion();

    /// <summary>Reads the number of GLES extensions (GL_NUM_EXTENSIONS).</summary>
    /// <returns>The count.</returns>
    int GlExtensionCount();

    /// <summary>Reads one GLES extension name (glGetStringi).</summary>
    /// <param name="index">The index.</param>
    /// <returns>The name, or <see langword="null"/>.</returns>
    string? GlExtension(int index);

    /// <summary>Reads and clears the GLES error (glGetError).</summary>
    /// <returns>The error, zero for none.</returns>
    uint GlError();

    /// <summary>Waits for submitted GLES work (glFinish).</summary>
    void Finish();

    /// <summary>Submits the current context's GLES work without waiting (glFlush).</summary>
    void Flush();

    /// <summary>Inserts a fence after the current context's submitted work (glFenceSync, GL_SYNC_GPU_COMMANDS_COMPLETE).</summary>
    /// <returns>The sync object, visible to every context in the share group, or <see langword="null"/> when GLES made none.</returns>
    Handle? FenceSync();

    /// <summary>Deletes a fence (glDeleteSync).</summary>
    /// <param name="sync">The sync object <see cref="FenceSync"/> made.</param>
    void DeleteSync(Handle sync);

    /// <summary>
    /// Generates a framebuffer on the current context, binds it and attaches a texture's level zero as its colour
    /// attachment (glGenFramebuffers, glBindFramebuffer, glFramebufferTexture2D). Framebuffers are not shared between
    /// contexts.
    /// </summary>
    /// <param name="texture">The GL_TEXTURE_2D texture name.</param>
    /// <returns>The framebuffer name, zero when GLES generated none. Read <see cref="GlError"/> for the attachment.</returns>
    uint CreateFramebuffer(uint texture);

    /// <summary>Reads the bound framebuffer's completeness (glCheckFramebufferStatus; GL_FRAMEBUFFER_COMPLETE is 0x8CD5).</summary>
    /// <returns>The status.</returns>
    uint FramebufferStatus();

    /// <summary>Clears the bound framebuffer's colour to one colour (glClearColor, glClear).</summary>
    /// <param name="color">The colour.</param>
    void Clear(SKColor color);

    /// <summary>Binds the default framebuffer and deletes a framebuffer (glBindFramebuffer, glDeleteFramebuffers).</summary>
    /// <param name="framebuffer">The framebuffer name.</param>
    void DeleteFramebuffer(uint framebuffer);

    /// <summary>Creates the Skia GL interface and context on the current context.</summary>
    /// <returns>What Skia could create.</returns>
    SkiaCreation CreateSkia();

    /// <summary>Submits Skia work.</summary>
    void FlushSkia();

    /// <summary>Submits Skia work and waits for the GPU to complete it.</summary>
    void FlushSkiaAndWait();

    /// <summary>Tells Skia that GL state changed outside it.</summary>
    void ResetSkia();

    /// <summary>Abandons the Skia context, discarding its deferred references.</summary>
    void AbandonSkia();

    /// <summary>Wraps the window framebuffer (RGBA8, bottom-left origin) as a Skia surface.</summary>
    /// <param name="width">The pixel width.</param>
    /// <param name="height">The pixel height.</param>
    /// <returns>The surface, or <see langword="null"/> when Skia could not wrap it.</returns>
    SKSurface? CreateWindowTarget(int width, int height);

    /// <summary>Creates an offscreen RGBA premultiplied surface on the GPU context.</summary>
    /// <param name="width">The pixel width.</param>
    /// <param name="height">The pixel height.</param>
    /// <returns>The surface, or <see langword="null"/> when Skia could not allocate it.</returns>
    SKSurface? CreateSurface(int width, int height);

    /// <summary>Allocates an owned RGBA8 GLES texture (glGenTextures, linear filtering, edge clamp, glTexStorage2D).</summary>
    /// <param name="width">The pixel width.</param>
    /// <param name="height">The pixel height.</param>
    /// <returns>The texture; its name is zero when GLES generated none. Read <see cref="GlError"/> for the allocation.</returns>
    GpuTexture CreateTexture(int width, int height);

    /// <summary>Wraps an owned texture as its Skia render surface (top-left origin) on the window's Skia context, stored on the texture.</summary>
    /// <param name="texture">The texture <see cref="CreateTexture"/> allocated.</param>
    /// <returns>Whether Skia wrapped it.</returns>
    bool WrapOwnedTexture(GpuTexture texture);

    /// <summary>Wraps an owned texture as its Skia render surface (top-left origin) on the import side's Skia context, stored on the texture.</summary>
    /// <param name="import">The import side <see cref="CreateImportContext"/> made, current on this thread.</param>
    /// <param name="texture">The texture <see cref="CreateTexture"/> allocated on the import context.</param>
    /// <returns>Whether Skia wrapped it.</returns>
    bool WrapImportTexture(Handle import, GpuTexture texture);

    /// <summary>
    /// Releases an owned texture: its Skia surface and backend texture description, then the GLES texture when GLES
    /// generated one; its name is zero afterwards, and a second call does nothing.
    /// </summary>
    /// <param name="texture">The texture.</param>
    void DeleteOwnedTexture(GpuTexture texture);

    /// <summary>
    /// Resolves the DMA-BUF image import entry points (eglCreateImageKHR, eglDestroyImageKHR,
    /// glEGLImageTargetTexture2DOES); throws <see cref="NotSupportedException"/> when EGL does not expose one.
    /// </summary>
    void BindImageImport();

    /// <summary>Creates an EGL image from DMA-BUF attributes (EGL_LINUX_DMA_BUF_EXT).</summary>
    /// <param name="attributes">The EGL_NONE-terminated attribute list.</param>
    /// <returns>The image, or <see langword="null"/> when EGL rejected it.</returns>
    Handle? CreateDmaBufImage(int[] attributes);

    /// <summary>Destroys an EGL image.</summary>
    /// <param name="image">The image <see cref="CreateDmaBufImage"/> made.</param>
    /// <returns>Whether the call succeeded.</returns>
    bool DestroyImage(Handle image);

    /// <summary>Generates a texture and binds an EGL image to it as a two-dimensional texture.</summary>
    /// <param name="image">The image <see cref="CreateDmaBufImage"/> made.</param>
    /// <returns>The texture name, zero when GLES generated none. Read <see cref="GlError"/> for the binding.</returns>
    uint TextureFromImage(Handle image);

    /// <summary>Deletes a texture created by <see cref="TextureFromImage"/>.</summary>
    /// <param name="texture">The texture name.</param>
    void DeleteTexture(uint texture);

    /// <summary>Wraps an RGBA8 texture as a Skia GPU image (top-left origin, premultiplied).</summary>
    /// <param name="texture">The texture name.</param>
    /// <param name="width">The pixel width.</param>
    /// <param name="height">The pixel height.</param>
    /// <returns>The image, or <see langword="null"/> when Skia could not wrap it.</returns>
    SKImage? WrapTexture(uint texture, int width, int height);

    /// <summary>Releases the Skia GL context and interface; later calls do nothing. The EGL handles stay.</summary>
    void ReleaseSkia();

    /// <summary>Waits on the CPU for a fence (glClientWaitSync); a zero timeout only polls it.</summary>
    /// <param name="sync">The sync object <see cref="FenceSync"/> made.</param>
    /// <param name="flushFirst">Whether to flush the current context first (GL_SYNC_FLUSH_COMMANDS_BIT).</param>
    /// <param name="timeoutNanoseconds">The longest wait in nanoseconds; zero polls.</param>
    /// <returns>What the wait reported.</returns>
    GlSyncWait ClientWaitSync(Handle sync, bool flushFirst, ulong timeoutNanoseconds);

    /// <summary>
    /// Copies a two-dimensional RGBA8 texture into a texture <see cref="WrapImportTexture"/> wrapped, on the import side's
    /// Skia context (a clear, then a nearest-neighbour draw at the origin), submits it, fences it and waits on the CPU for
    /// that fence only (glClientWaitSync with the flush bit), then deletes the fence.
    /// </summary>
    /// <param name="import">The import side <see cref="CreateImportContext"/> made, current on this thread.</param>
    /// <param name="source">The source texture name, such as one <see cref="TextureFromImage"/> bound to an EGL image.</param>
    /// <param name="target">The wrapped target texture, at the source's size.</param>
    /// <param name="timeoutNanoseconds">The longest wait for the copy, in nanoseconds.</param>
    /// <returns>What the wait reported; <see cref="GlSyncWait.WaitFailed"/> also when Skia could not wrap the source or GLES made no fence.</returns>
    GlSyncWait CopyToTexture(Handle import, uint source, GpuTexture target, ulong timeoutNanoseconds);

    /// <summary>Opens the EGL display of an X11 connection (eglGetDisplay).</summary>
    /// <param name="x11Display">The X11 connection <see cref="IX11Window.OpenDisplay"/> opened.</param>
    /// <returns>Whether EGL returned a display.</returns>
    bool OpenDisplay(Handle x11Display);

    /// <summary>Creates the presentation surface on an X11 window.</summary>
    /// <param name="window">The X11 window <see cref="IX11Window.CreateWindow"/> created with the chosen visual.</param>
    /// <returns>Whether EGL returned a surface.</returns>
    bool CreateWindowSurface(Handle window);
}
