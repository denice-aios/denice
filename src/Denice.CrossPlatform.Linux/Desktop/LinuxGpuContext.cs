// Copyright (c) Denice.ai. All rights reserved.

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Denice.CrossPlatform.Failures;
using Denice.CrossPlatform.Linux.Hardware.Desktop;
using Denice.CrossPlatform.Linux.Native;
using SkiaSharp;

namespace Denice.CrossPlatform.Linux.Desktop;

/// <summary>
/// Owns an X11/EGL GLES3 context and the Skia renderer on its creating thread. It keeps the decisions — the start-up
/// order, the required extensions, the hardware-renderer check, EGL error reporting and the teardown order — and reaches
/// EGL, GLES and Skia's GPU context only through <see cref="IEglGraphics"/>, so that logic runs against a fake on any
/// machine.
/// </summary>
[SuppressMessage("Design", "CA2216", Justification = "The graphics thread releases EGL and X11 resources in dependency order.")]
internal sealed class LinuxGpuContext : IDisposable
{
    /// <summary>The renderer names of software rasterizers, which the desktop refuses (matched case-insensitively).</summary>
    internal static readonly IReadOnlyList<string> SoftwareRenderers = ["llvmpipe", "softpipe", "Software Rasterizer", "SwiftShader"];

    private static readonly IX11Display X11 = X11Display.Shared;

    private readonly IEglGraphics _egl;
    private readonly nint _connection;
    private readonly Func<int, ILinuxWindow> _createWindow;
    private ILinuxWindow? _window;
    private bool _contextCreated;
    private bool _surfaceCreated;
    private bool _disposed;

    private LinuxGpuContext(IEglGraphics egl, nint connection, Func<int, ILinuxWindow> createWindow)
    {
        _egl = egl;
        _connection = connection;
        _createWindow = createWindow;
    }

    /// <summary>Gets the client EGL version string (EGL_NO_DISPLAY) read when GLES functions were resolved.</summary>
    internal string EglClientVersion => _egl.ClientVersion;

    /// <summary>Gets the client EGL extension string (EGL_NO_DISPLAY) read when GLES functions were resolved.</summary>
    internal string EglClientExtensions => _egl.ClientExtensions;

    /// <summary>Gets the GPU adapter borrowed by the texture owners, the browser importer and the recorder.</summary>
    internal IEglGraphics Egl => _disposed ? throw new ObjectDisposedException(nameof(LinuxGpuContext)) : _egl;

    /// <summary>Gets the owned native window.</summary>
    internal ILinuxWindow Window => _window ?? throw new ObjectDisposedException(nameof(LinuxGpuContext));

    /// <summary>Gets the actual GL renderer string.</summary>
    internal string Renderer { get; private set; } = string.Empty;

    /// <summary>Gets the EGL display extension list.</summary>
    internal string Extensions { get; private set; } = string.Empty;

    /// <summary>Gets a value indicating whether native cleanup reported failure.</summary>
    internal bool CleanupFailed { get; private set; }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _egl.Dispose();
        if (_egl.Display != 0)
        {
            CleanupFailed |= !_egl.ReleaseCurrent();
            if (_surfaceCreated)
            {
                CleanupFailed |= !_egl.DestroySurface();
            }

            if (_contextCreated)
            {
                CleanupFailed |= !_egl.DestroyContext();
            }

            CleanupFailed |= !_egl.Terminate();
        }

        _window?.Dispose();
        _window = null;
        if (_connection != 0)
        {
            _ = X11.CloseDisplay(_connection);
        }

        _disposed = true;
    }

    /// <summary>Creates a GLES3 window using the current graphical session.</summary>
    /// <param name="width">The initial client width.</param>
    /// <param name="height">The initial client height.</param>
    /// <param name="failures">The run's graphics recorder, which the startup X error handler reports its failures through.</param>
    /// <returns>The graphics owner.</returns>
    internal static LinuxGpuContext Create(int width, int height, ICallbackFailures failures)
    {
        ArgumentNullException.ThrowIfNull(failures);
        nint connection = X11.OpenDefaultDisplay();
        if (connection == 0)
        {
            throw new InvalidOperationException("DENICE requires a usable X11 graphical session.");
        }

        var result = new LinuxGpuContext(EglGraphics.Create(), connection, visual => LinuxWindow.Create(connection, visual, width, height));

        // The desktop must construct graphics before calling browser.Start,
        // which initializes CEF and its own Xlib clients.
        using var errors = X11StartupErrors.Begin(connection, failures);
        result.Start();
        errors.Complete();
        return result;
    }

    /// <summary>Creates the context on a given GPU adapter and window factory, with no X11 connection of its own.</summary>
    /// <param name="egl">The GPU adapter, owned by the result.</param>
    /// <param name="createWindow">Creates the window for the chosen configuration's X11 visual; owned by the result.</param>
    /// <returns>The graphics owner.</returns>
    internal static LinuxGpuContext Create(IEglGraphics egl, Func<int, ILinuxWindow> createWindow)
    {
        ArgumentNullException.ThrowIfNull(egl);
        ArgumentNullException.ThrowIfNull(createWindow);
        var result = new LinuxGpuContext(egl, 0, createWindow);
        result.Start();
        return result;
    }

    /// <summary>Gets a value indicating whether a GL renderer string names no identifiable hardware renderer.</summary>
    /// <param name="renderer">The GL_RENDERER string.</param>
    /// <returns>Whether the renderer is empty or a software rasterizer.</returns>
    internal static bool IsSoftwareRenderer(string renderer) =>
        string.IsNullOrWhiteSpace(renderer) || SoftwareRenderers.Any(name => renderer.Contains(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Gets a value indicating whether a space-separated extension list names an extension exactly.</summary>
    /// <param name="extensions">The extension list.</param>
    /// <param name="name">The exact extension name.</param>
    /// <returns>Whether the list contains the name.</returns>
    internal static bool HasExtension(string extensions, string name) =>
        extensions.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains(name, StringComparer.Ordinal);

    /// <summary>Makes the owned context current on the calling thread before native or Skia work.</summary>
    internal void MakeCurrent()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Require(_egl.MakeCurrent(), "make the GLES context current");
    }

    /// <summary>Releases the owned context from the calling thread, so the desktop's other thread can make it current next.</summary>
    internal void ReleaseCurrent()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Require(_egl.ReleaseCurrent(), "release the GLES context");
    }

    /// <summary>
    /// Makes the context current on the calling thread for the window's release: between the desktop's GPU scopes it is
    /// current on no thread, and its textures and Skia are released with it current. A failure is a cleanup failure.
    /// </summary>
    internal void BindForRelease()
    {
        if (!_disposed && _egl.Display != 0 && _contextCreated && _surfaceCreated)
        {
            CleanupFailed |= !_egl.MakeCurrent();
        }
    }

    /// <summary>Wraps the EGL window framebuffer.</summary>
    /// <returns>A temporary Skia surface borrowing the window framebuffer.</returns>
    internal SKSurface CreateWindowTarget()
    {
        MakeCurrent();
        SKSizeI size = Window.Size;
        if (size.Width <= 0 || size.Height <= 0)
        {
            throw new InvalidOperationException("The X11 drawable has no visible area.");
        }

        return _egl.CreateWindowTarget(size.Width, size.Height)
            ?? throw new InvalidOperationException("Skia could not wrap the EGL window framebuffer.");
    }

    /// <summary>Submits Skia work and presents the composed frame.</summary>
    internal void Present()
    {
        _egl.FlushSkia();
        Require(_egl.SwapBuffers(), "present the EGL window surface");
    }

    /// <summary>Requires an EGL extension before invoking its entry points.</summary>
    /// <param name="name">The exact extension name.</param>
    internal void RequireExtension(string name)
    {
        if (!HasExtension(Extensions, name))
        {
            throw new NotSupportedException("The selected EGL display does not support " + name + ".");
        }
    }

    /// <summary>Requires an actual GLES extension rather than only an exported function pointer.</summary>
    /// <param name="name">The exact GLES extension name.</param>
    internal void RequireGlExtension(string name)
    {
        MakeCurrent();
        int count = _egl.GlExtensionCount();
        for (int index = 0; index < count; index++)
        {
            if (string.Equals(_egl.GlExtension(index), name, StringComparison.Ordinal))
            {
                return;
            }
        }

        throw new NotSupportedException("The selected GLES context does not support " + name + ".");
    }

    private void Require(bool success, string operation)
    {
        if (!success)
        {
            throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"EGL could not {operation}; error 0x{_egl.LastError:X4}."));
        }
    }

    private void Start()
    {
        try
        {
            Initialize();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private void Initialize()
    {
        Require(_egl.OpenDisplay(_connection), "open the X11 EGL display");
        Require(_egl.Initialize(), "initialize the X11 EGL display");
        Extensions = _egl.QueryExtensions();

        // Every GLES function is resolved through EGL here, after eglInitialize and before any GL call.
        _egl.BindGles(Extensions);
        Require(_egl.SelectGles(), "select GLES");
        Require(_egl.ChooseConfig(out int count), "choose an RGBA8 GLES3 configuration");
        Require(count != 0, "find an RGBA8 GLES3 configuration");
        Require(_egl.ReadVisual(out int visual), "read the X11 visual");
        _window = _createWindow(visual);
        _contextCreated = _egl.CreateContext();
        Require(_contextCreated, "create the GLES3 context");
        _surfaceCreated = _egl.CreateWindowSurface(Window.Handle);
        Require(_surfaceCreated, "create the presentation surface");
        MakeCurrent();
        Renderer = _egl.ReadRenderer();
        if (IsSoftwareRenderer(Renderer))
        {
            throw new NotSupportedException("The EGL display supplied no identifiable hardware renderer: " + Renderer);
        }

        switch (_egl.CreateSkia())
        {
            case SkiaCreation.IncompleteInterface:
                throw new InvalidOperationException("The GLES interface is incomplete for Skia.");
            case SkiaCreation.NoContext:
                throw new InvalidOperationException("Skia could not create the Linux GPU context.");
            default:
                break;
        }
    }
}
