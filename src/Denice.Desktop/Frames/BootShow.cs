// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Audio;

namespace Denice.Desktop.Frames;

/// <summary>
/// The boot show the host draws from the window's first frame (orb-startup.html): the orb starts tight, its core becomes
/// the Adaptive AI Enterprise mark, an abrupt jitter switches it on with the Inviting sound, and it opens into the Denice orb
/// at idle. Its beats are the approved animation's lengths, and each is its minimum hold: tight 0-0.6 s, the mark
/// 0.6-2.0 s, the jitter 2.0-2.35 s, the opening 2.35-3.9 s and idle 3.9-4.5 s. It plays stored clips of the orb's motion
/// graph (<see cref="OrbMotion"/>), each one of its stored variations drawn at random, so nothing is calculated as it plays.
/// Tim: "SO maybe the startup is 3 clips.  Leadin (with some variation).  Loop (with some variaiton)  Jitter to Start (with
/// Some variation)." The lead-in plays the beats to the formed mark; the mark then holds as loops of 10 to 30 frames back to
/// itself ("Make the loop only say 10 to 30 frames (so a fraction of a second) so we can exit out quicly"); and the
/// jitter to start plays the jitter and the opening into the idle orb, which then walks its ring. Readiness drives it, as
/// Tim agreed: the jitter starts at the first return to the mark, at or after the mark's minimum hold, that leaves the
/// sound its lead before it once Denice is ready; a fast start plays straight through. Tim: "some parts of it (liek the
/// Adaptive AI enterprise logo) should be held for min time." The show follows the page's motion preference until ready,
/// and keeps the one it had at ready for the rest. When the jitter to start ends the show has finished (<see cref="Finished"/>),
/// which the run reports to the start's timeline once. Ready fixes when its sound starts, its lead before the jitter
/// (<see cref="SoundAt"/>); the run's frames hand it to the browser mixer then, which plays it at that moment whether or not
/// a frame is drawn, as Tim approved: "Yes, we can make them independent." Times are seconds on the run's frame clock. Not
/// thread-safe: its owner serializes its calls.
/// </summary>
internal sealed class BootShow
{
    /// <summary>The mark beat's start: the core starts becoming the mark.</summary>
    internal const double MarkFrom = 0.6;

    /// <summary>The jitter beat's start at the earliest: the mark's minimum hold ends here.</summary>
    internal const double JitterFrom = 2.0;

    /// <summary>The opening beat's start: the orb opens into the Denice orb.</summary>
    internal const double OpenFrom = 2.35;

    /// <summary>The idle beat's start: the Denice orb at idle.</summary>
    internal const double IdleFrom = 3.9;

    /// <summary>The show's end, when idle's beat has run.</summary>
    internal const double End = 4.5;

    private const double MarkRadius = 0.75;
    private const uint WalkSeed = 23;
    private readonly OrbRig _rig;
    private readonly OrbOpening _opening;
    private readonly OrbDegraded _degraded;
    private readonly SeededRandom _walk = new(WalkSeed);
    private readonly Queue<int> _plannedLoops = new();
    private readonly HostSound _sound;
    private readonly HostSound _reducedSound;
    private double _jitterAt = double.PositiveInfinity;
    private bool _reduced;
    private int _edge;
    private int _route;
    private double _clipStart;

    private BootShow(OrbMotion motion, HostSound sound, HostSound reducedSound)
    {
        _rig = motion.Rig;
        _opening = motion.Opening;
        _degraded = OrbDegraded.Over(_rig);
        _sound = sound;
        _reducedSound = reducedSound;
        _edge = _rig.FindEdge(OrbClip.LeadIn);
        _route = Pick(_rig.Edges[_edge].Routes);
    }

    /// <summary>Gets a value indicating whether the show has reached idle's end.</summary>
    internal bool Finished { get; private set; }

    /// <summary>Gets a value indicating whether Denice's readiness has reached the show.</summary>
    internal bool IsReady => Sound is not null;

    /// <summary>Gets the time the jitter starts, once ready has reached the show; otherwise positive infinity.</summary>
    internal double JitterAt => _jitterAt;

    /// <summary>Gets the sound the show plays, chosen by the motion preference at ready; <see langword="null"/> before ready.</summary>
    internal HostSound? Sound { get; private set; }

    /// <summary>Gets the time the sound starts, its lead before the jitter, once ready has reached the show; otherwise positive infinity.</summary>
    internal double SoundAt { get; private set; } = double.PositiveInfinity;

    /// <summary>Gets a value indicating whether the orb is Degraded now (<see cref="OrbDegraded.Shown"/>).</summary>
    internal bool Degraded => _degraded.Shown;

    /// <summary>Creates the show with the embedded Inviting sounds.</summary>
    /// <returns>The show, before its first frame.</returns>
    internal static BootShow Create() =>
        Create(HostSound.Inviting, HostSound.InvitingReduced);

    /// <summary>Creates the show with the given sounds, playing the stored motion embedded in the app.</summary>
    /// <param name="sound">The sound played at the jitter, lined up on its cue.</param>
    /// <param name="reducedSound">The sound played instead with reduced motion.</param>
    /// <returns>The show, before its first frame.</returns>
    internal static BootShow Create(HostSound sound, HostSound reducedSound) =>
        Create(OrbMotion.Stored, sound, reducedSound);

    /// <summary>Creates the show with the given sounds over the given stored motion.</summary>
    /// <param name="motion">The orb's stored motion, whose boot clips the show plays.</param>
    /// <param name="sound">The sound played at the jitter, lined up on its cue.</param>
    /// <param name="reducedSound">The sound played instead with reduced motion.</param>
    /// <returns>The show, before its first frame.</returns>
    internal static BootShow Create(OrbMotion motion, HostSound sound, HostSound reducedSound)
    {
        ArgumentNullException.ThrowIfNull(motion);
        ArgumentNullException.ThrowIfNull(sound);
        ArgumentNullException.ThrowIfNull(reducedSound);
        return new BootShow(motion, sound, reducedSound);
    }

    /// <summary>
    /// Gets the orb's look at a time of the show on its own beats, with no hold: the approved animation's look (orb-startup.js
    /// lookAt), which the bake stores in the boot clips. Reduced motion has no jitter and nothing moves; each change is a
    /// quick fade.
    /// </summary>
    /// <param name="t">The show's time in seconds.</param>
    /// <param name="reduced">Whether the reader prefers reduced motion.</param>
    /// <returns>The look.</returns>
    internal static OrbLook LookAt(double t, bool reduced)
    {
        if (t < JitterFrom)
        {
            return t < MarkFrom ? TightLook(t, reduced) : MarkLook(t, reduced);
        }

        if (reduced)
        {
            return ReducedAfterMark(t);
        }

        return t < OpenFrom ? JitterLook(t) : OpenLook(t);
    }

    /// <summary>The mark's hold: the formed mark the loops play until the jitter.</summary>
    /// <param name="reduced">Whether the reader prefers reduced motion.</param>
    /// <returns>The look.</returns>
    internal static OrbLook HoldLook(bool reduced) => MarkLook(JitterFrom, reduced);

    /// <summary>Follows the page's motion preference; once ready has reached the show, the preference it had then stays.</summary>
    /// <param name="reduced">Whether the reader prefers reduced motion.</param>
    internal void FollowMotion(bool reduced)
    {
        if (!IsReady)
        {
            _reduced = reduced;
        }
    }

    /// <summary>
    /// Denice is ready: the jitter starts at the first return to the mark that leaves the sound its lead before it, the sound
    /// starts that lead before the jitter, and the mark loops until then are drawn now. Only the first call counts.
    /// </summary>
    /// <param name="seconds">The time ready reached the show.</param>
    internal void Ready(double seconds)
    {
        if (IsReady)
        {
            return;
        }

        HostSound sound = _reduced ? _reducedSound : _sound;
        Sound = sound;
        int loop = _rig.FindEdge(OrbClip.Loop);
        double jitterAt = _clipStart + _rig.Seconds(_edge, _route);
        while (jitterAt - sound.LeadSeconds < seconds)
        {
            int route = Pick(_rig.Edges[loop].Routes);
            _plannedLoops.Enqueue(route);
            jitterAt += _rig.Seconds(loop, route);
        }

        _jitterAt = jitterAt;
        SoundAt = jitterAt - sound.LeadSeconds;
    }

    /// <summary>
    /// Gets what the orb plays in a frame, recording the show's end when the jitter to start has played.
    /// </summary>
    /// <param name="seconds">The frame's time.</param>
    /// <returns>The pose: the stored clip, its route, the time into it and its look.</returns>
    internal OrbPose Advance(double seconds)
    {
        while (seconds - _clipStart >= _rig.Seconds(_edge, _route))
        {
            _clipStart += _rig.Seconds(_edge, _route);
            Arrive();
        }

        double into = seconds - _clipStart;
        return new OrbPose(_opening.Look(_rig.Edges[_edge].Clip, _reduced, into), _edge, _route, into);
    }

    /// <summary>
    /// Gets what the orb plays in a frame, as <see cref="Advance(double)"/>, with the Degraded look while any part is Down
    /// (<see cref="OrbDegraded"/>).
    /// </summary>
    /// <param name="seconds">The frame's time.</param>
    /// <param name="anyDown">Whether any part is Down in this frame.</param>
    /// <returns>The pose, with its Degraded look.</returns>
    internal OrbPose Advance(double seconds, bool anyDown)
    {
        OrbPose pose = Advance(seconds);
        return pose with { Degraded = _degraded.Next(pose, seconds, anyDown) };
    }

    private static double Smooth(double x) => OrbLook.Smooth(x);

    private static double Mix(double from, double to, double u) => (from * (1 - u)) + (to * u);

    private static OrbLook TightLook(double t, bool reduced) =>
        OrbLook.Tight with { Fade = Smooth(t / (reduced ? 0.2 : 0.25)), Still = reduced };

    /// <summary>The mark beat; at <see cref="JitterFrom"/> it is the formed mark the show holds until ready.</summary>
    private static OrbLook MarkLook(double t, bool reduced)
    {
        if (reduced)
        {
            // The tight orb fades out, then the mark fades in.
            const double markIn = 0.7;
            double fade = t < markIn ? 1 - Smooth((t - MarkFrom) / 0.1) : Smooth((t - markIn) / 0.1);
            return OrbLook.Tight with { Radius = MarkRadius, Morph = 1, Filaments = 0.1, Fade = fade, Still = true };
        }

        double u = Smooth((t - MarkFrom) / 0.55);
        return OrbLook.Tight with { Radius = Mix(OrbLook.Tight.Radius, MarkRadius, u), Morph = u, Filaments = Mix(0.5, 0.1, u) };
    }

    private static OrbLook JitterLook(double t)
    {
        double k = (t - JitterFrom) / (OpenFrom - JitterFrom);
        double morph = t < JitterFrom + 0.1 ? 1 : 1 - Smooth((t - JitterFrom - 0.1) / 0.15);
        return OrbLook.Tight with { Radius = MarkRadius, Filaments = 0.25 + (0.75 * k), Morph = morph, Jitter = 1 - (0.4 * k) };
    }

    private static OrbLook OpenLook(double t)
    {
        double u = Smooth((t - OpenFrom) / (IdleFrom - OpenFrom));
        OrbLook idle = OrbLook.Idle;
        return idle with
        {
            Radius = Mix(MarkRadius, idle.Radius, u),
            Density = Mix(OrbLook.Tight.Density, idle.Density, u),
            Core = Mix(OrbLook.Tight.Core, idle.Core, u),
            Filaments = Mix(1, idle.Filaments, u),
        };
    }

    /// <summary>Reduced motion after the mark: the mark fades out, then the idle orb fades in, still.</summary>
    private static OrbLook ReducedAfterMark(double t)
    {
        const double markOut = 0.15;
        return t < JitterFrom + markOut
            ? OrbLook.Tight with { Radius = MarkRadius, Morph = 1, Filaments = 0.1, Fade = 1 - Smooth((t - JitterFrom) / markOut), Still = true }
            : OrbLook.Idle with { Fade = Smooth((t - JitterFrom - markOut) / 0.2), Still = true };
    }

    /// <summary>A clip has reached its keyframe: the next clip of the walk, and one of its routes.</summary>
    private void Arrive()
    {
        OrbEdge played = _rig.Edges[_edge];
        if (played.Clip is OrbClip.LeadIn or OrbClip.Loop)
        {
            bool jitter = _clipStart >= _jitterAt - 1e-9;
            _edge = _rig.FindEdge(jitter ? OrbClip.JitterToStart : OrbClip.Loop, played.To);
            _route = !jitter && _plannedLoops.Count > 0 ? _plannedLoops.Dequeue() : Pick(_rig.Edges[_edge].Routes);
            return;
        }

        if (played.Clip == OrbClip.JitterToStart && !Finished)
        {
            Finished = true;
        }

        _edge = _rig.FindEdge(OrbClip.Idle, played.To);
        _route = Pick(_rig.Edges[_edge].Routes);
    }

    private int Pick(int count) => Math.Min(count - 1, (int)(_walk.Next() * count));
}
