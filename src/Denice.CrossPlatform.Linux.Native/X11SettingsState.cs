// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>A settings watch <see cref="X11Settings"/> opened: its own connection and the two atoms it reads by.</summary>
/// <param name="display">The watch's own display connection.</param>
/// <param name="selection">The screen's <c>_XSETTINGS_S</c> selection atom.</param>
/// <param name="settings">The <c>_XSETTINGS_SETTINGS</c> property atom.</param>
internal sealed class X11SettingsState(nint display, nuint selection, nuint settings)
{
    /// <summary>Gets the watch's own display connection.</summary>
    internal nint Display { get; } = display;

    /// <summary>Gets the screen's <c>_XSETTINGS_S</c> selection atom.</summary>
    internal nuint Selection { get; } = selection;

    /// <summary>Gets the <c>_XSETTINGS_SETTINGS</c> property atom.</summary>
    internal nuint Settings { get; } = settings;
}
