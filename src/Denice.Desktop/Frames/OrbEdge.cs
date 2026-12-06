// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.Desktop.Frames;

/// <summary>One edge of the orb's motion graph: a clip from one keyframe to another, with its stored routes.</summary>
/// <param name="Clip">The clip's kind.</param>
/// <param name="From">The keyframe it leaves.</param>
/// <param name="To">The keyframe it reaches.</param>
/// <param name="FirstRoute">The index of its first route among all the rig's routes.</param>
/// <param name="Routes">Its stored routes, each one variation of the clip with its own length.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct OrbEdge(OrbClip Clip, int From, int To, int FirstRoute, int Routes);
