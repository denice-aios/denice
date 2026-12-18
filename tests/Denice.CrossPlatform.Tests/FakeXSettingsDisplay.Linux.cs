// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Linux.Native;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// An X server with a desktop's settings manager and no desktop behind it, as one connection sees it: the test starts,
/// changes and ends the manager (the owner of the screen's <c>_XSETTINGS_S0</c> selection and its
/// <c>_XSETTINGS_SETTINGS</c> property), and the server sends the connection the events it asked for, as X does. It
/// records whether the manager was found and read under a server grab. Members a settings reader never calls throw.
/// </summary>
internal sealed class FakeXSettingsDisplay : IX11Display
{
    /// <summary>The connection the fake opens.</summary>
    internal const nint Connection = 0x7;

    private const nuint Root = 0x1;
    private const int PropertyNotify = 28;
    private const int DestroyNotify = 17;
    private const int ClientMessage = 33;
    private const nint StructureNotifyMask = 1 << 17;
    private const nint PropertyChangeMask = 1 << 22;
    private readonly Dictionary<string, nuint> _atoms = [];
    private readonly Dictionary<nuint, nint> _selected = [];
    private readonly Queue<X11Event> _events = new();
    private nuint _manager;
    private byte[]? _settings;
    private int _grabs;

    /// <summary>Gets or sets a value indicating whether the display can be opened.</summary>
    internal bool Opens { get; set; } = true;

    /// <summary>Gets a value indicating whether every look at the manager was made under a server grab.</summary>
    internal bool ReadUnderGrab { get; private set; } = true;

    /// <summary>Gets a value indicating whether the grab was ended and the requests flushed after each read.</summary>
    internal bool Released => _grabs == 0 && Flushes > 0;

    /// <summary>Gets how many times the connection was flushed.</summary>
    internal int Flushes { get; private set; }

    /// <inheritdoc />
    public nint OpenDefaultDisplay() => Opens ? Connection : 0;

    /// <summary>Gets the connections closed, in order.</summary>
    internal List<nint> Closed { get; } = [];

    /// <inheritdoc />
    public int CloseDisplay(nint display)
    {
        Closed.Add(display);
        return 0;
    }

    /// <inheritdoc />
    public nuint RootWindow(nint display, int screen) => screen == 0 ? Root : throw new ArgumentOutOfRangeException(nameof(screen));

    /// <inheritdoc />
    public int DefaultScreen(nint display) => 0;

    /// <inheritdoc />
    public nuint InternAtom(nint display, string name)
    {
        if (!_atoms.TryGetValue(name, out nuint atom))
        {
            atom = (nuint)(0x100 + _atoms.Count);
            _atoms.Add(name, atom);
        }

        return atom;
    }

    /// <inheritdoc />
    public nuint SelectionOwner(nint display, nuint selection)
    {
        ReadUnderGrab &= _grabs > 0;
        return selection == InternAtom(display, "_XSETTINGS_S0") ? _manager : 0;
    }

    /// <inheritdoc />
    public int SelectInput(nint display, nuint window, nint mask)
    {
        ReadUnderGrab &= window == Root || _grabs > 0;
        _selected[window] = mask;
        return 1;
    }

    /// <inheritdoc />
    public byte[]? ReadProperty(nint display, nuint window, nuint property)
    {
        ReadUnderGrab &= _grabs > 0;
        return window == _manager && window != 0 && property == InternAtom(display, "_XSETTINGS_SETTINGS") ? _settings : null;
    }

    /// <inheritdoc />
    public int GrabServer(nint display)
    {
        _grabs++;
        return 1;
    }

    /// <inheritdoc />
    public int UngrabServer(nint display)
    {
        _grabs--;
        return 1;
    }

    /// <inheritdoc />
    public int Pending(nint display) => _events.Count;

    /// <inheritdoc />
    public X11Event NextEvent(nint display) => _events.Dequeue();

    /// <inheritdoc />
    public int Flush(nint display)
    {
        Flushes++;
        return 0;
    }

    /// <inheritdoc />
    public X11VisualInfo FindVisual(nint display, int visualId) => throw new NotSupportedException();

    /// <inheritdoc />
    public nuint CreateColormap(nint display, nuint window, nint visual) => throw new NotSupportedException();

    /// <inheritdoc />
    public int FreeColormap(nint display, nuint colormap) => throw new NotSupportedException();

    /// <inheritdoc />
    public nuint CreateWindow(nint display, nuint parent, in X11VisualInfo visual, uint width, uint height, nuint valueMask, in X11WindowAttributes attributes) =>
        throw new NotSupportedException();

    /// <inheritdoc />
    public int DestroyWindow(nint display, nuint window) => throw new NotSupportedException();

    /// <inheritdoc />
    public int MapWindow(nint display, nuint window) => throw new NotSupportedException();

    /// <inheritdoc />
    public int StoreName(nint display, nuint window, string name) => throw new NotSupportedException();

    /// <inheritdoc />
    public int SetMaximized(nint display, nuint window) => throw new NotSupportedException();

    /// <inheritdoc />
    public int SetProtocol(nint display, nuint window, nuint protocol) => throw new NotSupportedException();

    /// <inheritdoc />
    public void BeginErrorCapture(IX11ErrorTarget target) => throw new NotSupportedException();

    /// <inheritdoc />
    public void EndErrorCapture() => throw new NotSupportedException();

    /// <inheritdoc />
    public int Sync(nint display) => throw new NotSupportedException();

    /// <summary>Starts a settings manager on a new window, publishing the settings; X announces it on the root window.</summary>
    /// <param name="window">The manager's window.</param>
    /// <param name="settings">Its <c>_XSETTINGS_SETTINGS</c> property.</param>
    internal void StartManager(nuint window, byte[] settings)
    {
        _manager = window;
        _settings = settings;
        Send(Root, StructureNotifyMask, ClientMessage);
    }

    /// <summary>Changes the manager's settings, as the desktop does when the user changes one.</summary>
    /// <param name="settings">The new property.</param>
    internal void ChangeSettings(byte[] settings)
    {
        _settings = settings;
        Send(_manager, PropertyChangeMask, PropertyNotify);
    }

    /// <summary>Ends the manager: its window goes away.</summary>
    internal void EndManager()
    {
        Send(_manager, StructureNotifyMask, DestroyNotify);
        _manager = 0;
        _settings = null;
    }

    // X sends a window's event to the connection only when the connection asked for that kind on that window.
    private void Send(nuint window, nint mask, int type)
    {
        if (_selected.TryGetValue(window, out nint selected) && (selected & mask) != 0)
        {
            _events.Enqueue(new X11Event { Type = type, Window = window });
        }
    }
}
