// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Frames;

/// <summary>
/// When the orb is Degraded (status engineering design S1: each frame, any part Down gives the Degraded look). Tim: "Start
/// right away... let's see if that does it": Degraded goes in on the frame a part goes Down, and comes out on the frame
/// none is, with no wait for a keyframe and no least time held; it has no motion of its own, only amber and shoves laid
/// over the orb's own motion, so nothing jumps. Going in, the amber share eases in over one step (20 frames, 1/3 s);
/// coming out, it eases back over one step, from wherever it stood; the frame it changes on is the step's first; the orb is torn by shoves from the frame it goes in
/// until it has come all the way back out (<see cref="OrbJerk"/>). It is a modifier: both rigs' points take the same look
/// (Tim: "if the logo happened to be showing when we entered distressed state.  IT would also jerk in a way that works
/// with the deisressed jerk on the shell"). Played by the frames thread, one frame at a time.
/// </summary>
internal sealed class OrbDegraded
{
    /// <summary>The frames the amber takes to ease in or out: one step of the orb's shared keyframes.</summary>
    internal const int EaseFrames = OrbGraph.KeyFrames * OrbGraph.SharedEvery;

    /// <summary>The seconds the amber takes to ease in or out.</summary>
    internal const double EaseSeconds = (double)EaseFrames / OrbOpening.FramesPerSecond;

    private long _episode;
    private bool _down;
    private bool _shown;
    private double _wentIn;
    private double _changedAt;
    private double _amberFrom;
    private double _lastAmber;

    private OrbDegraded()
    {
    }

    /// <summary>
    /// Gets a value indicating whether the orb is Degraded: from the frame a part goes Down until the amber has eased all
    /// the way back out once none is.
    /// </summary>
    internal bool Shown => _shown;

    /// <summary>Creates the Degraded play, normal until a part goes Down.</summary>
    /// <returns>The play.</returns>
    internal static OrbDegraded Create() => new();

    /// <summary>The Degraded look for a frame: going in or coming out on the frame whether any part is Down changes.</summary>
    /// <param name="seconds">The frame's time, on the walk's clock.</param>
    /// <param name="anyDown">Whether any part is Down in this frame.</param>
    /// <returns>The look.</returns>
    internal OrbDegradedLook Next(double seconds, bool anyDown)
    {
        if (anyDown != _down)
        {
            _down = anyDown;
            _changedAt = seconds;
            _amberFrom = _lastAmber;
            if (anyDown && !_shown)
            {
                _shown = true;
                _episode++;
                _wentIn = seconds;
            }
        }

        if (!_shown)
        {
            return OrbDegradedLook.Normal;
        }

        // Counted in whole frames; the frame it changes on is the first of the step's frames, so the amber moves on that very frame.
        double frames = Math.Round((seconds - _changedAt) * OrbOpening.FramesPerSecond) + 1;
        double eased = Ease(Math.Clamp(frames / EaseFrames, 0, 1));
        double amber = _down ? _amberFrom + ((1 - _amberFrom) * eased) : _amberFrom * (1 - eased);
        if (!_down && eased >= 1)
        {
            _shown = false;
            _lastAmber = 0;
            return OrbDegradedLook.Normal;
        }

        _lastAmber = amber;
        return new OrbDegradedLook(amber, _episode, seconds - _wentIn);
    }

    // ring.html's transition: the colour eased over the step (half a cosine).
    private static double Ease(double x) => 0.5 - (0.5 * Math.Cos(Math.PI * x));
}
