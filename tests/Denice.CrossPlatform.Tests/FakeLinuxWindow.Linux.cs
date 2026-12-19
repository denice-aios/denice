// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Linux.Native;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The X11 side of the Linux window with no X server: the display the window is created on hands out a fixed drawable,
/// records the visual it was created with, the titles it shows and whether it was destroyed, and delivers the events a test
/// queues (a resize is a ConfigureNotify for the drawable).
/// </summary>
internal sealed class FakeLinuxWindow : IX11Display
{
    /// <summary>The drawable the window gets.</summary>
    internal const nuint Drawable = 0x42;

    private const nint Connection = 0x300;
    private const int ConfigureNotify = 22;
    private readonly Queue<X11Event> _events = new();

    /// <summary>Gets the X11 visual the window was created with, or null before it was created.</summary>
    internal int? Visual { get; private set; }

    /// <summary>Gets a value indicating whether the window was released.</summary>
    internal bool Disposed { get; private set; }

    /// <summary>Gets a value indicating whether the display connection was closed.</summary>
    internal bool Closed { get; private set; }

    /// <summary>Gets the titles shown, in order: the window's own first.</summary>
    internal List<string> Titles { get; } = [];

    /// <inheritdoc />
    public nint OpenDefaultDisplay() => Connection;

    /// <inheritdoc />
    public int CloseDisplay(nint display)
    {
        Closed = true;
        return 0;
    }

    /// <inheritdoc />
    public nuint RootWindow(nint display, int screen) => 0x1;

    /// <inheritdoc />
    public X11VisualInfo FindVisual(nint display, int visualId)
    {
        Visual = visualId;
        return new X11VisualInfo { Id = (nuint)visualId };
    }

    /// <inheritdoc />
    public nuint CreateColormap(nint display, nuint window, nint visual) => 0x2;

    /// <inheritdoc />
    public int FreeColormap(nint display, nuint colormap) => 0;

    /// <inheritdoc />
    public nuint CreateWindow(nint display, nuint parent, in X11VisualInfo visual, uint width, uint height, nuint valueMask, in X11WindowAttributes attributes) => Drawable;

    /// <inheritdoc />
    public int DestroyWindow(nint display, nuint window)
    {
        Disposed = true;
        return 0;
    }

    /// <inheritdoc />
    public int MapWindow(nint display, nuint window) => 0;

    /// <inheritdoc />
    public int StoreName(nint display, nuint window, string name)
    {
        Titles.Add(name);
        return 0;
    }

    /// <inheritdoc />
    public int DefaultScreen(nint display) => 0;

    /// <inheritdoc />
    public nuint SelectionOwner(nint display, nuint selection) => 0;

    /// <inheritdoc />
    public int SelectInput(nint display, nuint window, nint mask) => 1;

    /// <inheritdoc />
    public byte[]? ReadProperty(nint display, nuint window, nuint property) => null;

    /// <inheritdoc />
    public int GrabServer(nint display) => 1;

    /// <inheritdoc />
    public int UngrabServer(nint display) => 1;

    /// <inheritdoc />
    public nuint InternAtom(nint display, string name) => (nuint)(0x500 + name.Length);

    /// <inheritdoc />
    public int SetMaximized(nint display, nuint window) => 0;

    /// <inheritdoc />
    public int SetProtocol(nint display, nuint window, nuint protocol) => 1;

    /// <inheritdoc />
    public int Pending(nint display) => _events.Count;

    /// <inheritdoc />
    public X11Event NextEvent(nint display) => _events.Dequeue();

    /// <inheritdoc />
    public int Flush(nint display) => 0;

    /// <inheritdoc />
    public void BeginErrorCapture(IX11ErrorTarget target)
    {
    }

    /// <inheritdoc />
    public void EndErrorCapture()
    {
    }

    /// <inheritdoc />
    public int Sync(nint display) => 0;

    /// <summary>Queues the window manager's resize of the drawable, delivered on the window's next pump.</summary>
    /// <param name="width">The new pixel width.</param>
    /// <param name="height">The new pixel height.</param>
    internal void Resize(int width, int height) =>
        _events.Enqueue(new X11Event { Type = ConfigureNotify, MessageType = Drawable, Width = width, Height = height });
}
