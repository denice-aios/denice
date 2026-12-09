// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.CrossPlatform.Windows.Native;
using Denice.Desktop.Frames;

namespace Denice.CrossPlatform.Windows.Desktop;

/// <summary>
/// The Windows <see cref="IReduceMotionSetting"/>: the "Animation effects" setting (Settings, Accessibility, Visual
/// effects), read with <c>SPI_GETCLIENTAREAANIMATION</c> through user32's owner (<see cref="IWin32Window"/>); off is Reduce
/// Motion on. Windows signals its change to every top-level window as <c>WM_SETTINGCHANGE</c> with
/// <c>SPI_SETCLIENTAREAANIMATION</c>, which the desktop window hands here (<see cref="IsChange"/>, <see cref="Changed"/>).
/// Main thread only, the thread that pumps the window. Made only in the assembly's Register method.
/// </summary>
internal sealed class WindowsReduceMotion : IReduceMotionSetting
{
    // winuser.h: the message Windows sends top-level windows when a system setting changes, and the setting it names.
    private const uint SettingChange = 0x001A;
    private const nuint SetClientAreaAnimation = 0x1043;

    private bool _changed;

    /// <summary>Initializes a new instance of the <see cref="WindowsReduceMotion"/> class. Made only in the assembly's Register method.</summary>
    internal WindowsReduceMotion()
    {
    }

    /// <inheritdoc />
    public bool Read() => !ServiceLookup.Get<IWin32Window>().ReadClientAreaAnimation();

    /// <inheritdoc />
    public bool TakeChange()
    {
        bool changed = _changed;
        _changed = false;
        return changed;
    }

    /// <summary>Gets whether a window message is Windows' signal that the "Animation effects" setting changed.</summary>
    /// <param name="message">The message.</param>
    /// <param name="setting">The message's first parameter: for a setting change, the setting.</param>
    /// <returns><see langword="true"/> for <c>WM_SETTINGCHANGE</c> with <c>SPI_SETCLIENTAREAANIMATION</c>.</returns>
    internal static bool IsChange(uint message, nuint setting) => message == SettingChange && setting == SetClientAreaAnimation;

    /// <summary>Notes Windows' signal that the setting changed, which the desktop window received.</summary>
    internal void Changed() => _changed = true;
}
