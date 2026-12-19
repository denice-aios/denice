// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.Linux.Native;
using Denice.Desktop.Frames;

namespace Denice.CrossPlatform.Linux.Desktop;

/// <summary>
/// The Linux <see cref="IReduceMotionSetting"/>: the desktop's "enable animations" setting as its XSETTINGS manager
/// publishes it (<c>Gtk/EnableAnimations</c>, <see cref="XSettings"/>), read through the native library's settings watch
/// (<see cref="IX11Settings"/>) on a display connection of its own; 0 is Reduce Motion on, and a desktop with no settings
/// manager, or none that publishes the setting, has not turned it on. The watch reads the manager's property under a
/// server grab and signals a change when the manager's property changes, it ends, or a new manager announces itself. The
/// watch lasts until the setting is disposed. Main thread only. Made only in the assembly's Register method.
/// </summary>
internal sealed class LinuxReduceMotion : IReduceMotionSetting, IDisposable
{
    private Handle? _watch;

    /// <summary>Initializes a new instance of the <see cref="LinuxReduceMotion"/> class. Made only in the assembly's Register method.</summary>
    internal LinuxReduceMotion()
    {
    }

    /// <inheritdoc />
    public bool Read()
    {
        IX11Settings x11 = ServiceLookup.Get<IX11Settings>();
        _watch ??= x11.OpenWatch();
        byte[]? settings = x11.Read(_watch);
        return settings is not null && XSettings.ReadInteger(settings, XSettings.EnableAnimations) == 0;
    }

    /// <summary>Closes the watch's display connection, if it was opened.</summary>
    public void Dispose()
    {
        if (_watch is { } watch)
        {
            ServiceLookup.Get<IX11Settings>().CloseWatch(watch);
            _watch = null;
        }
    }

    /// <inheritdoc />
    public bool TakeChange() => _watch is not null && ServiceLookup.Get<IX11Settings>().TakeChange(_watch);
}
