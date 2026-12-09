// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Composition;
using Denice.CrossPlatform.Linux.Native;
using Denice.Desktop.Frames;

namespace Denice.CrossPlatform.Linux.Desktop;

/// <summary>
/// The Linux <see cref="IReduceMotionSetting"/>: the desktop's "enable animations" setting as its XSETTINGS manager
/// publishes it (<c>Gtk/EnableAnimations</c>, <see cref="XSettings"/>), read through libX11's owner
/// (<see cref="IX11Display"/>) on a display connection of its own; 0 is Reduce Motion on, and a desktop with no settings
/// manager, or none that publishes the setting, has not turned it on. The manager (the owner of the screen's
/// <c>_XSETTINGS_S</c> selection) is found and its property read under a server grab, so it cannot go away between the
/// requests. A change is signalled by the events this connection asks for: the manager's property changes and its end, and
/// a new manager's announcement on the root window; any of them is a change to read again. The connection lasts as long as
/// the process. Main thread only. Made only in the assembly's Register method.
/// </summary>
internal sealed class LinuxReduceMotion : IReduceMotionSetting
{
    // X.h: the event masks for a window's end and the root window's client messages, and for its property changes.
    private const nint StructureNotifyMask = 1 << 17;
    private const nint PropertyChangeMask = 1 << 22;

    private nint _display;
    private nuint _selection;
    private nuint _settings;

    /// <summary>Initializes a new instance of the <see cref="LinuxReduceMotion"/> class. Made only in the assembly's Register method.</summary>
    internal LinuxReduceMotion()
    {
    }

    /// <inheritdoc />
    public bool Read()
    {
        IX11Display x11 = ServiceLookup.Get<IX11Display>();
        if (_display == 0)
        {
            Connect(x11);
        }

        byte[]? settings = null;
        _ = x11.GrabServer(_display);
        try
        {
            nuint manager = x11.SelectionOwner(_display, _selection);
            if (manager != 0)
            {
                _ = x11.SelectInput(_display, manager, PropertyChangeMask | StructureNotifyMask);
                settings = x11.ReadProperty(_display, manager, _settings);
            }
        }
        finally
        {
            _ = x11.UngrabServer(_display);
            _ = x11.Flush(_display);
        }

        return settings is not null && XSettings.ReadInteger(settings, XSettings.EnableAnimations) == 0;
    }

    /// <inheritdoc />
    public bool TakeChange()
    {
        if (_display == 0)
        {
            return false;
        }

        IX11Display x11 = ServiceLookup.Get<IX11Display>();
        bool changed = false;
        while (x11.Pending(_display) != 0)
        {
            _ = x11.NextEvent(_display);
            changed = true;
        }

        return changed;
    }

    private void Connect(IX11Display x11)
    {
        nint display = x11.OpenDefaultDisplay();
        if (display == 0)
        {
            throw new InvalidOperationException("X11 could not open the display to read the Reduce Motion setting.");
        }

        int screen = x11.DefaultScreen(display);
        _selection = x11.InternAtom(display, "_XSETTINGS_S" + screen.ToString(CultureInfo.InvariantCulture));
        _settings = x11.InternAtom(display, "_XSETTINGS_SETTINGS");
        _ = x11.SelectInput(display, x11.RootWindow(display, screen), StructureNotifyMask);
        _display = display;
    }
}
