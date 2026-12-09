// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Frames;

/// <summary>
/// When the orb is Degraded (status engineering design S1: each frame, any part Down gives the Degraded look). Tim: "EVERY
/// even key frame is the same key frame as the idle ... THIS way we can go in and out of it on every other key frame"; the
/// idle ring's keyframes are 10 frames apart, so normal and Degraded share every other one, 20 frames (1/3 s) apart, and
/// Degraded goes in and out only there. Each 20-frame path between shared keyframes is one of: normal; going in (a jerk
/// path, the amber share easing in); Degraded (a jerk path, all of it amber: "every path jerks while Degraded"); coming
/// out (a jerk path, the amber easing back). The boot show has no shared keyframes, so the orb stays normal until it idles.
/// Played by the frames thread, one frame at a time.
/// </summary>
internal sealed class OrbDegraded
{
    /// <summary>The frames between shared keyframes: two idle keyframe steps of 10 frames.</summary>
    internal const int PathFrames = 20;

    private const double PathSeconds = (double)PathFrames / OrbOpening.FramesPerSecond;

    private readonly OrbRig _rig;
    private readonly int _firstIdleKey;
    private PathKind _kind = PathKind.Normal;
    private int _edge = -1;
    private long _path;
    private double _pathStart;

    private OrbDegraded(OrbRig rig)
    {
        _rig = rig;
        _firstIdleKey = rig.Edges[rig.FindEdge(OrbClip.Idle)].From;
    }

    private enum PathKind
    {
        Normal,
        GoingIn,
        Held,
        ComingOut,
    }

    /// <summary>
    /// Gets a value indicating whether the orb is Degraded: from the shared keyframe where it starts going in until the
    /// shared keyframe where it has come all the way back out.
    /// </summary>
    internal bool Shown => _kind != PathKind.Normal;

    /// <summary>Creates the Degraded play over the orb's motion graph, normal until its first shared keyframe.</summary>
    /// <param name="rig">The rig whose idle ring the orb walks.</param>
    /// <returns>The play.</returns>
    internal static OrbDegraded Over(OrbRig rig)
    {
        ArgumentNullException.ThrowIfNull(rig);
        return new OrbDegraded(rig);
    }

    /// <summary>
    /// The Degraded look for a frame: at each shared keyframe the next path is chosen from whether any part is Down now.
    /// </summary>
    /// <param name="pose">The frame's pose, from the orb's walk.</param>
    /// <param name="seconds">The frame's time, on the walk's clock.</param>
    /// <param name="anyDown">Whether any part is Down in this frame.</param>
    /// <returns>The look.</returns>
    internal OrbDegradedLook Next(in OrbPose pose, double seconds, bool anyDown)
    {
        if (pose.Edge < 0 || _rig.Edges[pose.Edge].Clip != OrbClip.Idle)
        {
            _edge = pose.Edge;
            return Look(seconds);
        }

        if (pose.Edge != _edge && (_rig.Edges[pose.Edge].From - _firstIdleKey) % 2 == 0)
        {
            _kind = NextKind(anyDown);
            _path++;
            _pathStart = seconds - pose.ClipSeconds;
        }

        _edge = pose.Edge;
        return Look(seconds);
    }

    // ring.html's transition: the colour and the slices change together, eased over the path (half a cosine).
    private static double Ease(double x) => 0.5 - (0.5 * Math.Cos(Math.PI * x));

    // The path after a shared keyframe: Degraded goes in and stays while any part is Down, and comes out once none is.
    private PathKind NextKind(bool anyDown) => (_kind, anyDown) switch
    {
        (PathKind.Normal or PathKind.ComingOut, true) => PathKind.GoingIn,
        (PathKind.GoingIn or PathKind.Held, true) => PathKind.Held,
        (PathKind.GoingIn or PathKind.Held, false) => PathKind.ComingOut,
        _ => PathKind.Normal,
    };

    private OrbDegradedLook Look(double seconds)
    {
        double progress = Math.Clamp((seconds - _pathStart) / PathSeconds, 0, 1);
        return _kind switch
        {
            PathKind.GoingIn => new OrbDegradedLook(Ease(progress), _path, progress),
            PathKind.Held => new OrbDegradedLook(1, _path, progress),
            PathKind.ComingOut => new OrbDegradedLook(1 - Ease(progress), _path, progress),
            _ => OrbDegradedLook.Normal,
        };
    }
}
