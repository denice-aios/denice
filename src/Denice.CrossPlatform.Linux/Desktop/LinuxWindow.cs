// Copyright (c) Denice.ai. All rights reserved.

using System.Diagnostics.CodeAnalysis;
using Denice.Abstractions.Contracts;
using Denice.CrossPlatform.Linux.Native;
using Denice.Desktop.Browser;
using Denice.Desktop.Frames;
using SkiaSharp;

namespace Denice.CrossPlatform.Linux.Desktop;

/// <summary>Owns an X11 window while its display connection remains borrowed.</summary>
[SuppressMessage("Design", "CA2216", Justification = "X11 resources are released by the owning desktop thread.")]
internal sealed class LinuxWindow : ILinuxWindow
{
    private static readonly IX11Display X11 = X11Display.Shared;
    private readonly nint _display;
    private readonly nuint _colormap;
    private readonly nuint _protocols;
    private readonly nuint _deleteWindow;
    private bool _disposed;
    private bool _destroyed;
    private IPlatformBrowser? _browser;

    private LinuxWindow(nint display, nuint handle, nuint colormap, int width, int height)
    {
        _display = display;
        Handle = handle;
        _colormap = colormap;
        Size = new SKSizeI(width, height);
        _protocols = X11.InternAtom(display, "WM_PROTOCOLS");
        _deleteWindow = X11.InternAtom(display, "WM_DELETE_WINDOW");
    }

    /// <inheritdoc />
    public nuint Handle { get; }

    /// <inheritdoc />
    public SKSizeI Size { get; private set; }

    /// <inheritdoc />
    public bool CloseRequested { get; private set; }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        if (!_destroyed)
        {
            _ = X11.DestroyWindow(_display, Handle);
        }

        _ = X11.FreeColormap(_display, _colormap);
        _disposed = true;
    }

    /// <inheritdoc />
    public void AttachBrowser(IPlatformBrowser browser) => _browser = browser;

    /// <inheritdoc />
    public void ShowTitle(string title)
    {
        _ = X11.StoreName(_display, Handle, title);
        _ = X11.Flush(_display);
    }

    /// <inheritdoc />
    public void Pump()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        while (X11.Pending(_display) != 0)
        {
            X11Event value = X11.NextEvent(_display);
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
            else if (value.Window == Handle && _browser is not null)
            {
                SendPointer(value);
            }
        }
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
        X11VisualInfo visual = X11.FindVisual(display, visualId);
        nuint root = X11.RootWindow(display, visual.Screen);
        nuint colormap = X11.CreateColormap(display, root, visual.Visual);
        nuint handle = 0;
        try
        {
            // Pointer buttons/motion/leave and structure notifications. The window
            // manager receives WM_DELETE_WINDOW so the GPU owner can release first.
            var attributes = new X11WindowAttributes { Colormap = colormap, EventMask = (1 << 2) | (1 << 3) | (1 << 5) | (1 << 6) | (1 << 17) };
            handle = X11.CreateWindow(display, root, in visual, (uint)width, (uint)height, (1U << 11) | (1U << 13), in attributes);
            if (handle == 0)
            {
                throw new InvalidOperationException("X11 could not create the desktop window.");
            }

            var window = new LinuxWindow(display, handle, colormap, width, height);
            if (X11.SetProtocol(display, handle, window._deleteWindow) == 0)
            {
                throw new InvalidOperationException("X11 could not register ordered window shutdown.");
            }

            _ = X11.StoreName(display, handle, "DENICE — Native GPU Prototype");

            // Tim: start "max screen as much as the OS will easily allow": the window manager's maximize hint.
            _ = X11.SetMaximized(display, handle);
            _ = X11.MapWindow(display, handle);
            _ = X11.Flush(display);
            return window;
        }
        catch
        {
            if (handle != 0)
            {
                _ = X11.DestroyWindow(display, handle);
            }

            _ = X11.FreeColormap(display, colormap);
            throw;
        }
    }

    private void SendPointer(X11Event value)
    {
        if (_browser is null)
        {
            return;
        }

        if (!OrbScene.TryToScene(value.X, value.Y, Size.Width, Size.Height, Size, out SKPointI scene))
        {
            return;
        }

        int x = scene.X;
        int y = scene.Y;
        switch (value.Type)
        {
            case 6:
                _browser.MouseMove(x, y, false);
                break;
            case 8:
                _browser.MouseMove(-1, -1, true);
                break;
            case 4 or 5 when value.Button is >= 1 and <= 3:
                _browser.MouseClick(x, y, (int)value.Button - 1, value.Type == 5, 1);
                break;
            case 4 when value.Button is >= 4 and <= 7:
                _browser.MouseWheel(x, y, value.Button switch { 6 => -120, 7 => 120, _ => 0 }, value.Button switch { 4 => 120, 5 => -120, _ => 0 });
                break;
        }
    }
}
