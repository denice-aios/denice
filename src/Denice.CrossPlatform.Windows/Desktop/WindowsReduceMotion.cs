// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.CrossPlatform.Windows.Native;
using Denice.Desktop.Frames;

namespace Denice.CrossPlatform.Windows.Desktop;

/// <summary>
/// The Windows <see cref="IReduceMotionSetting"/>: the "Animation effects" setting (Settings, Accessibility, Visual
/// effects), read with <c>SPI_GETCLIENTAREAANIMATION</c> through user32's owner (<see cref="IWin32Window"/>); off is Reduce
/// Motion on. Windows signals its change to every top-level window as <c>WM_SETTINGCHANGE</c> with
/// <c>SPI_SETCLIENTAREAANIMATION</c>, which the owner decodes as <see cref="WindowEventKind.ReduceMotionChanged"/> and the
/// desktop window hands here (<see cref="Changed"/>).
/// Main thread only, the thread that pumps the window. Made only in the assembly's Register method.
/// </summary>
internal sealed class WindowsReduceMotion : IReduceMotionSetting
{
    private bool _changed;

    /// <summary>Initializes a new instance of the <see cref="WindowsReduceMotion"/> class. Made only in the assembly's Register method.</summary>
    internal WindowsReduceMotion()
    {
    }

    /// <inheritdoc />
    public bool Read() => !ServiceLookup.Get<IWin32Window>().ReadAnimationEffects();

    /// <inheritdoc />
    public bool TakeChange()
    {
        bool changed = _changed;
        _changed = false;
        return changed;
    }

    /// <summary>Notes Windows' signal that the setting changed, which the desktop window received.</summary>
    internal void Changed() => _changed = true;
}
