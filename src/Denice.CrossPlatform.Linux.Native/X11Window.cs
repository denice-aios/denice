// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>
/// The <see cref="IX11Window"/> task over libX11's owner (<see cref="IX11Display"/>): the desktop window's creation, title,
/// event decoding and release, and the startup protocol-error capture. One capture is open at a time:
/// <see cref="BeginErrorCapture"/> waits for an open capture on another thread to end, and refuses one nested on its own
/// thread. It makes no native call of its own. Made only in <see cref="Registration.Register"/>.
/// </summary>
internal sealed class X11Window : IX11Window, IX11ErrorTarget
{
    // Xlib's event types.
    private const int ButtonPress = 4;
    private const int ButtonRelease = 5;
    private const int MotionNotify = 6;
    private const int LeaveNotify = 8;
    private const int DestroyNotify = 17;
    private const int ConfigureNotify = 22;
    private const int ClientMessage = 33;

    // Pointer buttons, motion and leave, and structure notifications; the window manager sends WM_DELETE_WINDOW so the GPU
    // owner can release first. The attributes set are the event mask and the colormap.
    private const nint WindowEvents = (1 << 2) | (1 << 3) | (1 << 5) | (1 << 6) | (1 << 17);
    private const nuint EventMaskAndColormap = (1U << 11) | (1U << 13);

    private readonly object _gate = new();
    private nint _display;
    private int _error;
    private bool _active;

    /// <summary>Initializes a new instance of the <see cref="X11Window"/> class; made only in <see cref="Registration.Register"/>.</summary>
    internal X11Window()
    {
    }

    /// <inheritdoc />
    public Handle? OpenDisplay()
    {
        nint display = ServiceLookup.Get<IX11Display>().OpenDefaultDisplay();
        return display != 0 ? new X11Connection(display) : null;
    }

    /// <inheritdoc />
    public void CloseDisplay(Handle display) =>
        _ = ServiceLookup.Get<IX11Display>().CloseDisplay(OwnHandles.Pointer<X11Connection>(display));

    /// <inheritdoc />
    public bool OnError(nint display, byte errorCode)
    {
        // Xlib's error handler, on the thread that made the failing request, while the capture is open. The protocol error
        // is data: CompleteErrorCapture reports it on the startup thread.
        if (!_active || display != _display)
        {
            return false;
        }

        _error = errorCode;
        return true;
    }

    /// <inheritdoc />
    public void BeginErrorCapture(Handle display)
    {
        nint connection = OwnHandles.Pointer<X11Connection>(display);
        Monitor.Enter(_gate);
        if (_active)
        {
            Monitor.Exit(_gate);
            throw new InvalidOperationException("X11 startup error scopes cannot be nested.");
        }

        try
        {
            _display = connection;
            _error = 0;
            _active = true;
            ServiceLookup.Get<IX11Display>().BeginErrorCapture(this);
        }
        catch
        {
            Reset();
            Monitor.Exit(_gate);
            throw;
        }
    }

    /// <inheritdoc />
    public int CompleteErrorCapture()
    {
        _ = ServiceLookup.Get<IX11Display>().Sync(_display);
        return _error;
    }

    /// <inheritdoc />
    public void EndErrorCapture()
    {
        if (!_active)
        {
            return;
        }

        try
        {
            ServiceLookup.Get<IX11Display>().EndErrorCapture();
        }
        finally
        {
            Reset();
            Monitor.Exit(_gate);
        }
    }

    /// <inheritdoc />
    public Handle CreateWindow(Handle display, int visualId, int width, int height, string title)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        ArgumentNullException.ThrowIfNull(title);
        nint connection = OwnHandles.Pointer<X11Connection>(display);
        IX11Display x11 = ServiceLookup.Get<IX11Display>();
        X11VisualInfo visual = x11.FindVisual(connection, visualId);
        nuint root = x11.RootWindow(connection, visual.Screen);
        nuint colormap = x11.CreateColormap(connection, root, visual.Visual);
        nuint window = 0;
        try
        {
            var attributes = new X11WindowAttributes { Colormap = colormap, EventMask = WindowEvents };
            window = x11.CreateWindow(connection, root, in visual, (uint)width, (uint)height, EventMaskAndColormap, in attributes);
            if (window == 0)
            {
                throw new InvalidOperationException("X11 could not create the desktop window.");
            }

            var state = new X11WindowState(connection, window, colormap, x11.InternAtom(connection, "WM_PROTOCOLS"), x11.InternAtom(connection, "WM_DELETE_WINDOW"));
            if (x11.SetProtocol(connection, window, state.DeleteWindow) == 0)
            {
                throw new InvalidOperationException("X11 could not register ordered window shutdown.");
            }

            _ = x11.StoreName(connection, window, title);

            // Tim: start "max screen as much as the OS will easily allow": the window manager's maximize hint.
            _ = x11.SetMaximized(connection, window);
            _ = x11.MapWindow(connection, window);
            _ = x11.Flush(connection);
            return new X11WindowReference(state);
        }
        catch
        {
            if (window != 0)
            {
                _ = x11.DestroyWindow(connection, window);
            }

            _ = x11.FreeColormap(connection, colormap);
            throw;
        }
    }

    /// <inheritdoc />
    public void SetTitle(Handle window, string title)
    {
        ArgumentNullException.ThrowIfNull(title);
        X11WindowState state = OwnHandles.Value<X11WindowReference, X11WindowState>(window);
        IX11Display x11 = ServiceLookup.Get<IX11Display>();
        _ = x11.StoreName(state.Display, state.Window, title);
        _ = x11.Flush(state.Display);
    }

    /// <inheritdoc />
    public LinuxWindowEvent NextEvent(Handle window)
    {
        X11WindowState state = OwnHandles.Value<X11WindowReference, X11WindowState>(window);
        IX11Display x11 = ServiceLookup.Get<IX11Display>();
        while (x11.Pending(state.Display) != 0)
        {
            X11Event value = x11.NextEvent(state.Display);
            if (Decode(state, value) is { } decoded)
            {
                return decoded;
            }
        }

        return default;
    }

    /// <inheritdoc />
    public void DestroyWindow(Handle window)
    {
        X11WindowState state = OwnHandles.Value<X11WindowReference, X11WindowState>(window);
        if (state.Released)
        {
            return;
        }

        IX11Display x11 = ServiceLookup.Get<IX11Display>();
        if (!state.Destroyed)
        {
            _ = x11.DestroyWindow(state.Display, state.Window);
        }

        _ = x11.FreeColormap(state.Display, state.Colormap);
        state.Released = true;
    }

    // ConfigureNotify and DestroyNotify name their window where a client message names its type.
    private static LinuxWindowEvent? Decode(X11WindowState state, X11Event value)
    {
        if (value.Type == ConfigureNotify && value.MessageType == state.Window)
        {
            return new LinuxWindowEvent(LinuxWindowEventKind.Resized, 0, 0, value.Width, value.Height, 0);
        }

        if (value.Type == ClientMessage && value.Window == state.Window && value.MessageType == state.Protocols && value.Format == 32 && (nuint)value.Data == state.DeleteWindow)
        {
            return new LinuxWindowEvent(LinuxWindowEventKind.CloseRequested, 0, 0, 0, 0, 0);
        }

        if (value.Type == DestroyNotify && value.MessageType == state.Window)
        {
            state.Destroyed = true;
            return new LinuxWindowEvent(LinuxWindowEventKind.Destroyed, 0, 0, 0, 0, 0);
        }

        if (value.Window != state.Window)
        {
            return null;
        }

        LinuxWindowEventKind kind = value.Type switch
        {
            MotionNotify => LinuxWindowEventKind.PointerMoved,
            LeaveNotify => LinuxWindowEventKind.PointerLeft,
            ButtonPress => LinuxWindowEventKind.ButtonPressed,
            ButtonRelease => LinuxWindowEventKind.ButtonReleased,
            _ => LinuxWindowEventKind.None,
        };
        return kind == LinuxWindowEventKind.None ? null : new LinuxWindowEvent(kind, value.X, value.Y, 0, 0, (int)value.Button);
    }

    private void Reset()
    {
        _active = false;
        _display = 0;
    }
}
