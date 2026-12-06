// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.Desktop.Frames;

/// <summary>
/// How the orb looks in one frame (the approved orb's look, denice-orb.js). Tim: "THERE is always a spehre (always) and it
/// may be ligher or heavior there may be activty going on inside of it (the core) and there is the core filiments reaching
/// out going in direcitons powering it.  THE filments is the gass for the orb it's it's material." Every look keeps the
/// sphere.
/// </summary>
/// <param name="Radius">The sphere's radius, as a share of idle's.</param>
/// <param name="Density">The sphere's density, 0..1: its dots' light and size (0.5 at idle).</param>
/// <param name="Filaments">The filaments' amount, 0..1: the connection lines' light (0.15 at idle).</param>
/// <param name="Core">The core's living activity (the nexus), 0..1.</param>
/// <param name="Morph">How far the core has become the mark, 0..1.</param>
/// <param name="Jitter">The power-on jitter, 0..1: the orb knocked about and its light flickering.</param>
/// <param name="Fade">The orb's light, 0..1.</param>
/// <param name="Still">Whether nothing drifts (reduced motion).</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct OrbLook(double Radius, double Density, double Filaments, double Core, double Morph, double Jitter, double Fade, bool Still)
{
    /// <summary>Gets the orb at idle (JARVIS's idle, orb.ts).</summary>
    internal static OrbLook Idle { get; } = new(1, 0.5, 0.15, 0, 0, 0, 1, false);

    /// <summary>Gets the orb at the start: tight and heavy, its core alive.</summary>
    internal static OrbLook Tight { get; } = new(0.55, 1, 0.5, 1, 0, 0, 1, false);

    /// <summary>Eases a change of look: 0 before it starts, 1 after it ends, smooth between (smoothstep).</summary>
    /// <param name="x">How far through the change, unclamped.</param>
    /// <returns>The eased amount, 0..1.</returns>
    internal static double Smooth(double x)
    {
        double u = Math.Clamp(x, 0, 1);
        return u * u * (3 - (2 * u));
    }
}
