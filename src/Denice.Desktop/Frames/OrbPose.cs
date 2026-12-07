// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.Desktop.Frames;

/// <summary>
/// What the orb plays in one frame: its look, and where it is in its motion graph, the clip (an edge of the rig), the
/// clip's route and the time into it. The orb only evaluates what is stored there.
/// </summary>
/// <param name="Look">How the orb looks.</param>
/// <param name="Edge">The rig's edge being played, or -1 for the orb at rest.</param>
/// <param name="Route">The edge's route.</param>
/// <param name="ClipSeconds">The time into the clip, in seconds.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct OrbPose(OrbLook Look, int Edge, int Route, double ClipSeconds)
{
    /// <summary>Gets how Degraded shows in this frame: normal unless a part is Down (<see cref="OrbDegraded"/>).</summary>
    internal OrbDegradedLook Degraded { get; init; }

    /// <summary>Gets the orb at rest with a look: no clip plays, so nothing moves but the look.</summary>
    /// <param name="look">The look.</param>
    /// <returns>The pose.</returns>
    internal static OrbPose AtRest(OrbLook look) => new(look, -1, 0, 0);
}
