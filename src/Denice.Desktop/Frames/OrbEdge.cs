// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.Desktop.Frames;

/// <summary>
/// One edge of the orb's motion graph: one 10-frame step from one keyframe to another. Both rigs (<see cref="OrbRig"/>)
/// store their own routes for every edge.
/// </summary>
/// <param name="Clip">The clip the step belongs to.</param>
/// <param name="From">The keyframe it leaves.</param>
/// <param name="To">The keyframe it reaches.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct OrbEdge(OrbClip Clip, int From, int To);
