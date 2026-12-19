// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Frames;

/// <summary>
/// The kinds of clip in the orb's motion graph. The boot show is three (Tim: "SO maybe the startup is 3 clips.  Leadin (with
/// some variation).  Loop (with some variaiton)  Jitter to Start (with Some variation)."), and the idle orb walks its ring
/// of keyframes. Every clip is a chain of 10-frame steps between keyframes (Tim: "KeyFrames every 10 frames").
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
}
