// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;

namespace Denice.Desktop.Frames;

/// <summary>
/// The one place Denice knows whether the OS's Reduce Motion setting is on (Tim: "THEY DON"T turn on REDUCED on their
/// OS!~"): on plays the base design, which keeps every motion to 3 a second; off allows the faster mode (Tim: "My point
/// was we should design for the reduced limit, and allow a faster mode for people who are not affected by it."). It reads
/// the OS's own setting (<see cref="IReduceMotionSetting"/>) on first use and again each time the OS signals a change, so
/// a change made while Denice runs is followed. Main thread only.
/// </summary>
internal sealed class MotionPreference
{
    private bool? _reduced;

    /// <summary>Initializes a new instance of the <see cref="MotionPreference"/> class. Made only in the assembly's Register method.</summary>
    internal MotionPreference()
    {
    }

    /// <summary>Gets whether the OS's Reduce Motion setting is on, read again when the OS has signalled a change.</summary>
    /// <returns><see langword="true"/> when Reduce Motion is on.</returns>
    internal bool Reduced()
    {
        IReduceMotionSetting setting = ServiceLookup.Get<IReduceMotionSetting>();
        if (setting.TakeChange() || _reduced is null)
        {
            _reduced = setting.Read();
        }

        return _reduced.Value;
    }
}
