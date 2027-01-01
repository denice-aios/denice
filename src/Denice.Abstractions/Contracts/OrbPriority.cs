// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>A showing's priority on the orb's stack (<see cref="IOrbDisplay"/>): a higher one shows first and cuts in.</summary>
public enum OrbPriority
{
    /// <summary>The lowest: shown when nothing else is asked.</summary>
    Ambient,

    /// <summary>An ordinary showing.</summary>
    Normal,

    /// <summary>An alert: cuts in before ambient and normal showings.</summary>
    Alert,

    /// <summary>Reserved for the boot show, the first showing; callers are refused it.</summary>
    Boot,
}
