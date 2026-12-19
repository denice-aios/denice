// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.Linux.Native;
using Denice.Desktop.Browser;
using Denice.Desktop.Frames;
using SkiaSharp;

namespace Denice.CrossPlatform.Linux.Desktop;

/// <summary>
/// Owns the desktop's X11 window (<see cref="IX11Window"/>) while its display connection remains borrowed: its size, its
/// close request, and the mapping of its pointer events to the browser's input.
/// </summary>
internal sealed class LinuxWindow : IDisposable
{
    private bool _disposed;

    private LinuxWindow(Handle handle, int width, int height)
    {
        Handle = handle;
        Size = new SKSizeI(width, height);
    }

    /// <summary>Gets the X11 window, which EGL's presentation surface is created on.</summary>
    internal Handle Handle { get; }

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

        ServiceLookup.Get<IX11Window>().DestroyWindow(Handle);
        _disposed = true;
    }

    /// <summary>Creates the X11 window using the visual selected by EGL.</summary>
    /// <param name="display">The borrowed X11 connection.</param>
    /// <param name="visualId">The EGL configuration's native visual.</param>
    /// <param name="width">Initial drawable width.</param>
    /// <param name="height">Initial drawable height.</param>
    /// <returns>The window owner.</returns>
    internal static LinuxWindow Create(Handle display, int visualId, int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        Handle window = ServiceLookup.Get<IX11Window>().CreateWindow(display, visualId, width, height, "DENICE — Native GPU Prototype");
        return new LinuxWindow(window, width, height);
    }

    /// <summary>Shows a status in the window title.</summary>
    /// <param name="title">The title.</param>
    internal void ShowTitle(string title) => ServiceLookup.Get<IX11Window>().SetTitle(Handle, title);

    /// <summary>Drains the pending X11 events: resizes, the close request and pointer input for the browser.</summary>
    /// <param name="browser">The browser that receives the pointer input.</param>
    /// <param name="fit">How the scene sits in the window.</param>
    internal void Pump(IPlatformBrowser browser, SceneFit fit)
    {
        ArgumentNullException.ThrowIfNull(browser);
        ObjectDisposedException.ThrowIf(_disposed, this);
        IX11Window x11 = ServiceLookup.Get<IX11Window>();
        for (LinuxWindowEvent next = x11.NextEvent(Handle); next.Kind != LinuxWindowEventKind.None; next = x11.NextEvent(Handle))
        {
            switch (next.Kind)
            {
                case LinuxWindowEventKind.Resized:
                    Size = new SKSizeI(next.Width, next.Height);
                    break;
                case LinuxWindowEventKind.CloseRequested or LinuxWindowEventKind.Destroyed:
                    CloseRequested = true;
                    break;
                default:
                    SendPointer(browser, next, fit);
                    break;
            }
        }
    }

    private void SendPointer(IPlatformBrowser browser, LinuxWindowEvent value, SceneFit fit)
    {
        if (!fit.TryToScene(value.X, value.Y, Size.Width, Size.Height, Size, out SKPointI scene))
        {
            return;
        }

        int x = scene.X;
        int y = scene.Y;
        switch (value.Kind)
        {
            case LinuxWindowEventKind.PointerMoved:
                browser.MouseMove(x, y, false);
                break;
            case LinuxWindowEventKind.PointerLeft:
                browser.MouseMove(-1, -1, true);
                break;
            case LinuxWindowEventKind.ButtonPressed or LinuxWindowEventKind.ButtonReleased when value.Button is >= 1 and <= 3:
                browser.MouseClick(x, y, value.Button - 1, value.Kind == LinuxWindowEventKind.ButtonReleased, 1);
                break;
            case LinuxWindowEventKind.ButtonPressed when value.Button is >= 4 and <= 7:
                browser.MouseWheel(x, y, value.Button switch { 6 => -120, 7 => 120, _ => 0 }, value.Button switch { 4 => 120, 5 => -120, _ => 0 });
                break;
        }
    }
}
