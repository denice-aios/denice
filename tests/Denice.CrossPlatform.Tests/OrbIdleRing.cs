// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Frames;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The stored idle ring walked frame by frame from its first keyframe, as the boot show walks it once it has opened: each
/// 10-frame step one route of each rig, the step and the keyframes passed counted from the walk's start.
/// </summary>
internal static class OrbIdleRing
{
    /// <summary>The seconds of one frame.</summary>
    internal const double Frame = 1.0 / OrbOpening.FramesPerSecond;

    /// <summary>Gets the idle orb's pose at a frame of the walk.</summary>
    /// <param name="graph">The motion graph.</param>
    /// <param name="frame">The frame, from the walk's start.</param>
    /// <param name="route">The route each rig takes on every step.</param>
    /// <returns>The pose, in the base design.</returns>
    internal static OrbPose Pose(OrbGraph graph, int frame, int route = 0)
    {
        int first = graph.Edges[graph.FindEdge(OrbClip.Idle)].From;
        int keys = frame / OrbGraph.KeyFrames;
        int edge = graph.FindEdge(OrbClip.Idle, first + (keys % OrbMotionBake.IdleKeys));
        return new OrbPose(OrbLook.Idle, edge, route, route, (frame % OrbGraph.KeyFrames) * Frame) { Key = keys, FogRoute = route };
    }
}
