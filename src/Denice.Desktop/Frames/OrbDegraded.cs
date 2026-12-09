// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Frames;

/// <summary>
/// When the orb is Degraded (status engineering design S1: each frame, any part Down gives the Degraded look). Tim: "EVERY
/// even key frame is the same key frame as the idle ... THIS way we can go in and out of it on every other key frame"; the
/// motion graph's keyframes are 10 frames apart, so Degraded goes in and out only at the shared keyframes, every other one
/// of the walk, 20 frames (1/3 s) apart, in the boot show as in idle. Each 20-frame path between shared keyframes is one
/// of: normal; going in (a jerk path, the amber share easing in); Degraded (a jerk path, all of it amber: "every path jerks
/// while Degraded"); coming out (a jerk path, the amber easing back). It is a modifier: both rigs' points take the same
/// look (Tim: "if the logo happened to be showing when we entered distressed state.  IT would also jerk in a way that
/// works with the deisressed jerk on the shell"). Played by the frames thread, one frame at a time.
/// </summary>
internal sealed class OrbDegraded
{
    /// <summary>The frames between shared keyframes.</summary>
    internal const int PathFrames = OrbGraph.KeyFrames * OrbGraph.SharedEvery;

    /// <summary>The seconds between shared keyframes.</summary>
    internal const double PathSeconds = (double)PathFrames / OrbOpening.FramesPerSecond;

    private PathKind _kind = PathKind.Normal;
    private long _key = -1;
    private long _path;
    private long _wentIn;
    private double _pathStart;

    private OrbDegraded()
    {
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

    /// <summary>Creates the Degraded play, normal until its first shared keyframe.</summary>
    /// <returns>The play.</returns>
    internal static OrbDegraded Create() => new();

    /// <summary>
    /// The Degraded look for a frame: at each shared keyframe the next path is chosen from whether any part is Down now.
    /// </summary>
    /// <param name="pose">The frame's pose, from the orb's walk.</param>
    /// <param name="seconds">The frame's time, on the walk's clock.</param>
    /// <param name="anyDown">Whether any part is Down in this frame.</param>
    /// <returns>The look.</returns>
    internal OrbDegradedLook Next(in OrbPose pose, double seconds, bool anyDown)
    {
        if (pose.Edge >= 0 && pose.Key != _key && pose.Key % OrbGraph.SharedEvery == 0)
        {
            _kind = NextKind(anyDown);
            _path++;
            _wentIn = _kind == PathKind.GoingIn ? _path : _wentIn;
            _pathStart = seconds - pose.Seconds;
        }

        _key = pose.Key;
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
            PathKind.Held => new OrbDegradedLook(1, _path, progress) { Since = _path - _wentIn },
            PathKind.ComingOut => new OrbDegradedLook(1 - Ease(progress), _path, progress) { Since = _path - _wentIn, ComingOut = true },
            _ => OrbDegradedLook.Normal,
        };
    }
}
