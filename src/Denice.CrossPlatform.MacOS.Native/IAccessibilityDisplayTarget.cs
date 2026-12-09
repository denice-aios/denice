// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>What the Mac's accessibility display options change notification is reported to (<see cref="IAccessibilityDisplay.Observe"/>).</summary>
internal interface IAccessibilityDisplayTarget
{
    /// <summary>Notes that the Mac's accessibility display options, Reduce Motion among them, changed.</summary>
    void OptionsChanged();
}
