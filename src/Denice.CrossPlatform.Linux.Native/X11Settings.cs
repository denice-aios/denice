// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>
/// The <see cref="IX11Settings"/> task over libX11's owner (<see cref="IX11Display"/>). The manager (the owner of the
/// screen's <c>_XSETTINGS_S</c> selection) is found and its property read under a server grab, so it cannot go away
/// between the requests. A change is signalled by the events the watch's connection asks for: the manager's property
/// changes and its end, and a new manager's announcement on the root window. It makes no native call of its own. Made
/// only in <see cref="Registration.Register"/>.
/// </summary>
internal sealed class X11Settings : IX11Settings
{
    // X.h: the event masks for a window's end and the root window's client messages, and for its property changes.
    private const nint StructureNotifyMask = 1 << 17;
    private const nint PropertyChangeMask = 1 << 22;

    /// <summary>Initializes a new instance of the <see cref="X11Settings"/> class; made only in <see cref="Registration.Register"/>.</summary>
    internal X11Settings()
    {
    }

    /// <inheritdoc />
    public Handle OpenWatch()
    {
        IX11Display x11 = ServiceLookup.Get<IX11Display>();
        nint display = x11.OpenDefaultDisplay();
        if (display == 0)
        {
            throw new InvalidOperationException("X11 could not open the display to read the Reduce Motion setting.");
        }

        int screen = x11.DefaultScreen(display);
        nuint selection = x11.InternAtom(display, "_XSETTINGS_S" + screen.ToString(CultureInfo.InvariantCulture));
        nuint settings = x11.InternAtom(display, "_XSETTINGS_SETTINGS");
        _ = x11.SelectInput(display, x11.RootWindow(display, screen), StructureNotifyMask);
        return new X11SettingsWatch(new X11SettingsState(display, selection, settings));
    }

    /// <inheritdoc />
    public void CloseWatch(Handle watch)
    {
        X11SettingsState state = OwnHandles.Value<X11SettingsWatch, X11SettingsState>(watch);
        _ = ServiceLookup.Get<IX11Display>().CloseDisplay(state.Display);
    }

    /// <inheritdoc />
    public byte[]? Read(Handle watch)
    {
        X11SettingsState state = OwnHandles.Value<X11SettingsWatch, X11SettingsState>(watch);
        IX11Display x11 = ServiceLookup.Get<IX11Display>();
        _ = x11.GrabServer(state.Display);
        try
        {
            nuint manager = x11.SelectionOwner(state.Display, state.Selection);
            if (manager == 0)
            {
                return null;
            }

            _ = x11.SelectInput(state.Display, manager, PropertyChangeMask | StructureNotifyMask);
            return x11.ReadProperty(state.Display, manager, state.Settings);
        }
        finally
        {
            _ = x11.UngrabServer(state.Display);
            _ = x11.Flush(state.Display);
        }
    }

    /// <inheritdoc />
    public bool TakeChange(Handle watch)
    {
        X11SettingsState state = OwnHandles.Value<X11SettingsWatch, X11SettingsState>(watch);
        IX11Display x11 = ServiceLookup.Get<IX11Display>();
        bool changed = false;
        while (x11.Pending(state.Display) != 0)
        {
            _ = x11.NextEvent(state.Display);
            changed = true;
        }

        return changed;
    }
}
