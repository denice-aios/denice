// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.CrossPlatform.MacOS.Native;
using Denice.Desktop.Frames;

namespace Denice.CrossPlatform.MacOS.Desktop;

/// <summary>
/// The macOS <see cref="IReduceMotionSetting"/>: System Settings, Accessibility, Display, Reduce motion, read as
/// <c>NSWorkspace</c>'s <c>accessibilityDisplayShouldReduceMotion</c> through AppKit's workspace owner
/// (<see cref="IAccessibilityDisplay"/>). The first read starts observing the workspace's accessibility display options
/// notification, which macOS posts on the main thread when the setting changes. Main thread only. Made only in the
/// assembly's Register method.
/// </summary>
internal sealed class MacReduceMotion : IReduceMotionSetting, IAccessibilityDisplayTarget
{
    private bool _observing;
    private volatile bool _changed;

    /// <summary>Initializes a new instance of the <see cref="MacReduceMotion"/> class. Made only in the assembly's Register method.</summary>
    internal MacReduceMotion()
    {
    }

    /// <inheritdoc />
    public bool Read()
    {
        IAccessibilityDisplay display = ServiceLookup.Get<IAccessibilityDisplay>();
        if (!_observing)
        {
            display.Observe(this);
            _observing = true;
        }

        return display.ShouldReduceMotion();
    }

    /// <inheritdoc />
    public bool TakeChange()
    {
        bool changed = _changed;
        _changed = false;
        return changed;
    }

    /// <inheritdoc />
    public void OptionsChanged() => _changed = true;
}
