// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Frames;

/// <summary>
/// The kinds of clip in the orb's motion graph. The boot show is three (Tim: "SO maybe the startup is 3 clips.  Leadin (with
/// some variation).  Loop (with some variaiton)  Jitter to Start (with Some variation)."), and the idle orb walks its ring
/// of keyframes.
/// </summary>
internal enum OrbClip
{
    /// <summary>The orb starts tight and its core becomes the mark: from the start keyframe to the mark keyframe.</summary>
    LeadIn = 0,

    /// <summary>The mark held: about a second from the mark keyframe back to itself, repeated until Denice is ready.</summary>
    Loop = 1,

    /// <summary>The jitter switches the orb on and it opens into the idle orb: from the mark keyframe to the idle ring.</summary>
    JitterToStart = 2,

    /// <summary>The idle orb: one keyframe of its ring to the next.</summary>
    Idle = 3,
}
