// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.Desktop.Frames;

/// <summary>
/// How Degraded shows in one frame (ring.html, decided 2026-12-06 and 2026-12-07): how far the orb's amber share has
/// turned amber and brighter, and, while a jerk path plays, which one and how far into it. Normal is
/// <see langword="default"/>: no amber and no jerk.
/// </summary>
/// <param name="Amber">How far the amber share has turned, 0..1: eased in over the path going in, out over the path coming out.</param>
/// <param name="Path">The jerk path playing, counted from 1 at the orb's first shared keyframe (each path its own angle), or 0 for none.</param>
/// <param name="Progress">How far into the jerk path, 0..1: the path's shove is zero at both of its shared keyframes.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct OrbDegradedLook(double Amber, long Path, double Progress)
{
    /// <summary>Gets the normal orb: no amber, no jerk.</summary>
    internal static OrbDegradedLook Normal => default;

    /// <summary>Gets how many paths have played since Degraded went in: 0 for the path going in.</summary>
    internal long Since { get; init; }

    /// <summary>Gets a value indicating whether this path is the one coming out, from Degraded back to normal.</summary>
    internal bool ComingOut { get; init; }

    /// <summary>Gets a value indicating whether a jerk path plays.</summary>
    internal bool Jerking => Path > 0;
}
