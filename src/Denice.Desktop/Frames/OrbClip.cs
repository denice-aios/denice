// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Frames;

/// <summary>
/// The kinds of clip in the orb's motion graph. The boot show is three (Tim: "SO maybe the startup is 3 clips.  Leadin (with
/// some variation).  Loop (with some variaiton)  Jitter to Start (with Some variation)."), the idle orb walks its ring
/// of keyframes, and a showing on the orb's stack (<see cref="OrbStage"/>) gathers from the ring into its figure, holds it
/// and releases it back to the ring (<see cref="OrbShowingBeats"/>). Every clip is a chain of 10-frame steps between
/// keyframes (Tim: "KeyFrames every 10 frames").
/// </summary>
internal enum OrbClip
{
    /// <summary>The orb starts tight and its core becomes the mark: the steps from the start keyframe to the mark keyframe.</summary>
    LeadIn = 0,

    /// <summary>The mark held: a step from the mark keyframe back to itself, chained one to three times until Denice is ready.</summary>
    Loop = 1,

    /// <summary>The jitter switches the orb on and it opens into the idle orb: the steps from the mark keyframe to the idle ring.</summary>
    JitterToStart = 2,

    /// <summary>The idle orb: one keyframe of its ring to the next.</summary>
    Idle = 3,

    /// <summary>The core gathers from the idle ring into a showing's figure: a step from any ring keyframe, then a chain to the figure keyframe.</summary>
    Gather = 4,

    /// <summary>A showing's figure held: a step from the figure keyframe back to itself, chained while it holds.</summary>
    Hold = 5,

    /// <summary>The figure released back to the idle orb: the steps from the figure keyframe to the idle ring.</summary>
    Release = 6,

    /// <summary>
    /// The boot show's jitter into a figure (Tim, Dec 15): when a showing waits as the mark has left, the core goes from the
    /// jitter's keyframe straight into the showing's figure instead of opening into the idle orb: one step onto a gather
    /// chain, then that chain to the figure keyframe, its look the jitter's settling into the held figure.
    /// </summary>
    JitterToFigure = 7,
}
