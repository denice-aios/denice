// Copyright (c) Denice.ai. All rights reserved.

using System.Diagnostics.CodeAnalysis;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.Linux.Native;
using Denice.Desktop.Browser;
using Denice.Desktop.Frames;
using SkiaSharp;

namespace Denice.CrossPlatform.Linux.Desktop;

/// <summary>Owns an X11 window while its display connection remains borrowed.</summary>
[SuppressMessage("Design", "CA2216", Justification = "X11 resources are released by the owning desktop thread.")]
internal sealed class LinuxWindow : IDisposable
{
    private readonly nint _display;
    private readonly nuint _colormap;
    private readonly nuint _protocols;
    private readonly nuint _deleteWindow;
    private bool _disposed;
    private bool _destroyed;

    private LinuxWindow(nint display, nuint handle, nuint colormap, int width, int height)
    {
        _display = display;
        Handle = handle;
        _colormap = colormap;
        Size = new SKSizeI(width, height);
        _protocols = ServiceLookup.Get<IX11Display>().InternAtom(display, "WM_PROTOCOLS");
        _deleteWindow = ServiceLookup.Get<IX11Display>().InternAtom(display, "WM_DELETE_WINDOW");
    }

    /// <summary>Gets the drawable X11 window identifier.</summary>
    internal nuint Handle { get; }

    /// <summary>Gets the latest drawable dimensions.</summary>
    internal SKSizeI Size { get; private set; }

    /// <summary>Gets a value indicating whether the owner should begin ordered shutdown.</summary>
    internal bool CloseRequested { get; private set; }

    /// <summary>Destroys the window, unless the server already did, and frees its colormap.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        if (!_destroyed)
        {
            _ = ServiceLookup.Get<IX11Display>().DestroyWindow(_display, Handle);
        }

        _ = ServiceLookup.Get<IX11Display>().FreeColormap(_display, _colormap);
        _disposed = true;
    }

    /// <summary>Creates the X11 window using the visual selected by EGL.</summary>
    /// <param name="display">The borrowed X11 connection.</param>
    /// <param name="visualId">The EGL configuration's native visual.</param>
    /// <param name="width">Initial drawable width.</param>
    /// <param name="height">Initial drawable height.</param>
    /// <returns>The window owner.</returns>
    internal static LinuxWindow Create(nint display, int visualId, int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        X11VisualInfo visual = ServiceLookup.Get<IX11Display>().FindVisual(display, visualId);
        nuint root = ServiceLookup.Get<IX11Display>().RootWindow(display, visual.Screen);
        nuint colormap = ServiceLookup.Get<IX11Display>().CreateColormap(display, root, visual.Visual);
        nuint handle = 0;
        try
        {
            // Pointer buttons/motion/leave and structure notifications. The window
            // manager receives WM_DELETE_WINDOW so the GPU owner can release first.
            var attributes = new X11WindowAttributes { Colormap = colormap, EventMask = (1 << 2) | (1 << 3) | (1 << 5) | (1 << 6) | (1 << 17) };
            handle = ServiceLookup.Get<IX11Display>().CreateWindow(display, root, in visual, (uint)width, (uint)height, (1U << 11) | (1U << 13), in attributes);
            if (handle == 0)
            {
                throw new InvalidOperationException("X11 could not create the desktop window.");
            }

            var window = new LinuxWindow(display, handle, colormap, width, height);
            if (ServiceLookup.Get<IX11Display>().SetProtocol(display, handle, window._deleteWindow) == 0)
            {
                throw new InvalidOperationException("X11 could not register ordered window shutdown.");
            }

            _ = ServiceLookup.Get<IX11Display>().StoreName(display, handle, "DENICE — Native GPU Prototype");

            // Tim: start "max screen as much as the OS will easily allow": the window manager's maximize hint.
            _ = ServiceLookup.Get<IX11Display>().SetMaximized(display, handle);
            _ = ServiceLookup.Get<IX11Display>().MapWindow(display, handle);
            _ = ServiceLookup.Get<IX11Display>().Flush(display);
            return window;
        }
        catch
        {
            if (handle != 0)
            {
                _ = ServiceLookup.Get<IX11Display>().DestroyWindow(display, handle);
            }

            _ = ServiceLookup.Get<IX11Display>().FreeColormap(display, colormap);
            throw;
        }
    }

    /// <summary>Shows a status in the window title.</summary>
    /// <param name="title">The title.</param>
    internal void ShowTitle(string title)
    {
        _ = ServiceLookup.Get<IX11Display>().StoreName(_display, Handle, title);
        _ = ServiceLookup.Get<IX11Display>().Flush(_display);
    }

    /// <summary>Drains the pending X11 events: resizes, the close request and pointer input for the browser.</summary>
    /// <param name="browser">The browser that receives the pointer input.</param>
    /// <param name="fit">How the scene sits in the window.</param>
    internal void Pump(IPlatformBrowser browser, SceneFit fit)
    {
        ArgumentNullException.ThrowIfNull(browser);
        ObjectDisposedException.ThrowIf(_disposed, this);
        while (ServiceLookup.Get<IX11Display>().Pending(_display) != 0)
        {
            X11Event value = ServiceLookup.Get<IX11Display>().NextEvent(_display);
            if (value.Type == 22 && value.MessageType == Handle)
            {
                Size = new SKSizeI(value.Width, value.Height);
            }
            else if (value.Type == 33 && value.Window == Handle && value.MessageType == _protocols && value.Format == 32 && (nuint)value.Data == _deleteWindow)
            {
                CloseRequested = true;
            }
            else if (value.Type == 17 && value.MessageType == Handle)
            {
                _destroyed = true;
                CloseRequested = true;
            }
            else if (value.Window == Handle)
            {
                SendPointer(browser, value, fit);
            }
        }
    }

    private void SendPointer(IPlatformBrowser browser, X11Event value, SceneFit fit)
    {
        if (!fit.TryToScene(value.X, value.Y, Size.Width, Size.Height, Size, out SKPointI scene))
        {
            return;
        }

        int x = scene.X;
        int y = scene.Y;
        switch (value.Type)
        {
            case 6:
                browser.MouseMove(x, y, false);
                break;
            case 8:
                browser.MouseMove(-1, -1, true);
                break;
            case 4 or 5 when value.Button is >= 1 and <= 3:
                browser.MouseClick(x, y, (int)value.Button - 1, value.Type == 5, 1);
                break;
            case 4 when value.Button is >= 4 and <= 7:
                browser.MouseWheel(x, y, value.Button switch { 6 => -120, 7 => 120, _ => 0 }, value.Button switch { 4 => 120, 5 => -120, _ => 0 });
                break;
        }
    }
}
