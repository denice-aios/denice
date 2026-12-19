// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Frames;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The OS's Reduce Motion setting with no OS behind it: the test sets the setting (<see cref="On"/>) as a user would in
/// the OS's settings, and signals the change (<see cref="Signal"/>) as the OS would; each read is counted.
/// </summary>
internal sealed class FakeReduceMotionSetting : IReduceMotionSetting
{
    private bool _changed;

    /// <summary>Gets or sets a value indicating whether the OS's Reduce Motion setting is on.</summary>
    internal bool On { get; set; }

    /// <summary>Gets how many times the setting was read.</summary>
    internal int Reads { get; private set; }

    /// <inheritdoc />
    public bool Read()
    {
        Reads++;
        return On;
    }

    /// <inheritdoc />
    public bool TakeChange()
    {
        bool changed = _changed;
        _changed = false;
        return changed;
    }

    /// <summary>Signals a change of the setting, as the OS does when the user changes it.</summary>
    internal void Signal() => _changed = true;
}
