// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Frames;

/// <summary>
/// The OS's own Reduce Motion setting and its change signal, one per OS, declared in the shared desktop core and owned in
/// each OS's implementation library: NSWorkspace's <c>accessibilityDisplayShouldReduceMotion</c> and its
/// accessibility-display-options notification on macOS; the "Animation effects" setting
/// (<c>SPI_GETCLIENTAREAANIMATION</c>) and the window's <c>WM_SETTINGCHANGE</c> on Windows; the XSETTINGS
/// <c>Gtk/EnableAnimations</c> value and its manager's property changes on Linux. Tim: "THEY DON"T turn on REDUCED on
/// their OS!~" - the OS setting is the switch. <see cref="MotionPreference"/> is the one reader. Main thread only.
/// </summary>
internal interface IReduceMotionSetting
{
    /// <summary>
    /// Reads the setting now. The first read also starts following the OS's change signal. An OS that has no value for
    /// the setting has not turned it on.
    /// </summary>
    /// <returns><see langword="true"/> when the OS's Reduce Motion setting is on.</returns>
    /// <exception cref="InvalidOperationException">The OS refused the read; the message says why.</exception>
    bool Read();

    /// <summary>Takes whether the OS has signalled a change of the setting since the last call; never waits.</summary>
    /// <returns><see langword="true"/> when the setting may have changed and should be read again.</returns>
    bool TakeChange();
}
