// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.Desktop.Frames;

/// <summary>
/// What the orb plays in one frame: its look, and where it is in its motion graph (<see cref="OrbGraph"/>), the step (an
/// edge), each rig's route for it and the time into it. The orb only evaluates what is stored there.
/// </summary>
/// <param name="Look">How the orb looks.</param>
/// <param name="Edge">The graph's edge being played, or -1 for the orb at rest.</param>
/// <param name="CoreRoute">The core rig's route for the edge.</param>
/// <param name="ShellRoute">The shell rig's route for the edge.</param>
/// <param name="Seconds">The time into the step, in seconds.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct OrbPose(OrbLook Look, int Edge, int CoreRoute, int ShellRoute, double Seconds)
{
    /// <summary>Gets the time into the step's clip, from the clip's first step: a boot clip's looks and jitter are stored on it.</summary>
    internal double ClipSeconds { get; init; }

    /// <summary>Gets the fog rig's route for the edge.</summary>
    internal int FogRoute { get; init; }

    /// <summary>Gets the jitter's stored variation, played through the jitter to start.</summary>
    internal int Variation { get; init; }

    /// <summary>Gets the keyframes the walk has passed: every <see cref="OrbGraph.SharedEvery"/>th one is shared.</summary>
    internal long Key { get; init; }

    /// <summary>
    /// Gets a value indicating whether the faster mode plays: only when the OS Reduce Motion setting is off. The base design
    /// keeps every motion to 3 a second (Tim: "My point was we should design for the reduced limit, and allow a faster mode
    /// for people who are not affected by it."; "THEY DON"T turn on REDUCED on their OS!~").
    /// </summary>
    internal bool Faster { get; init; }

    /// <summary>Gets how Degraded shows in this frame: normal unless a part is Down (<see cref="OrbDegraded"/>).</summary>
    internal OrbDegradedLook Degraded { get; init; }

    /// <summary>Gets how many times faster than the base design the orb's modifiers play.</summary>
    internal double Pace => Faster ? 2 : 1;

    /// <summary>Gets the orb at rest with a look: no step plays, so the rigs hold their rest.</summary>
    /// <param name="look">The look.</param>
    /// <returns>The pose.</returns>
    internal static OrbPose AtRest(OrbLook look) => new(look, -1, 0, 0, 0);
}
