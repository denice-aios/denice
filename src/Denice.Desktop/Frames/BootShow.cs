// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Audio;

namespace Denice.Desktop.Frames;

/// <summary>
/// The boot show the host draws from the window's first frame (orb-startup.html): the orb starts tight, its core becomes
/// the Adaptive AI Enterprise mark, an abrupt jitter switches it on with the Inviting sound, and it opens into the Denice orb
/// at idle. Its beats snap to the shared keyframes, 20 frames apart: the mark forms from frame 40 to 80, the jitter starts at
/// 120 and the mark leaves by 140 as the orb opens, the opening reaches idle at 240 and the show ends at 280. It plays stored
/// clips of the orb's motion graph (<see cref="OrbMotion"/>), each step one of its stored routes drawn at random, so nothing
/// is calculated as it plays. Tim: "SO maybe the startup is 3 clips.  Leadin (with some variation).  Loop (with some
/// variaiton)  Jitter to Start (with Some variation)." The lead-in plays the steps to the formed mark; the mark then holds as
/// loops of one to three 10-frame steps back to itself; and the jitter to start plays the jitter and the opening into the
/// idle orb, which then walks its ring. Readiness drives it, as Tim agreed: the jitter starts at the first return to the
/// mark, at or after the mark's minimum hold, that is a shared keyframe and leaves the warm-up its time once Denice is ready
/// and the coin has formed (Tim: "The thump means all start steps are done and the logo turn and static is a startup
/// step."). The warm-up, measured back from the thump (Tim: "Do the math the end of the static and the thump and the still
/// time shoudl align corectly."): the coin holds still for <see cref="CoinStillSeconds"/> before it, turns
/// <see cref="CoinTurns"/> full turns over <see cref="CoinTurnSeconds"/> before that, and the static, the sound's lead,
/// starts that lead before the thump, a moment before the turns. Tim: "some parts of it (liek the Adaptive AI enterprise logo) should be
/// held for min time." The default is the base design, which keeps every motion to 3 a second; the faster mode plays only
/// while the OS Reduce Motion setting is off. When the jitter to start ends the show has finished (<see cref="Finished"/>),
/// which the run reports to the start's timeline once. Ready fixes when its sound starts, its lead before the jitter
/// (<see cref="SoundAt"/>); the run's frames hand it to the browser mixer then, which plays it at that moment whether or not
/// a frame is drawn, as Tim approved: "Yes, we can make them independent." Times are seconds on the run's frame clock. Not
/// thread-safe: its owner serializes its calls.
/// </summary>
internal sealed class BootShow
{
    /// <summary>The mark beat's start, frame 40: the core starts becoming the mark.</summary>
    internal const double MarkFrom = 40.0 / OrbOpening.FramesPerSecond;

    /// <summary>The mark is formed, frame 80.</summary>
    internal const double MarkFormed = 80.0 / OrbOpening.FramesPerSecond;

    /// <summary>The jitter beat's start at the earliest, frame 120: the mark's minimum hold ends here and the mark leaves.</summary>
    internal const double JitterFrom = 120.0 / OrbOpening.FramesPerSecond;

    /// <summary>The opening beat's start, frame 140: the mark has left and the orb opens into the Denice orb.</summary>
    internal const double OpenFrom = 140.0 / OrbOpening.FramesPerSecond;

    /// <summary>The idle beat's start, frame 240: the Denice orb at idle.</summary>
    internal const double IdleFrom = 240.0 / OrbOpening.FramesPerSecond;

    /// <summary>The show's end, frame 280, when idle's beat has run.</summary>
    internal const double End = 280.0 / OrbOpening.FramesPerSecond;

    /// <summary>The fewest steps in one loop of the held mark.</summary>
    internal const int LoopStepsMin = 1;

    /// <summary>The most steps in one loop of the held mark.</summary>
    internal const int LoopStepsMax = 3;

    /// <summary>The coin's full turns in the warm-up: two flips, front to back to front (Tim: "the logo should only do two flips.  4 is too much.").</summary>
    internal const int CoinTurns = 1;

    /// <summary>The seconds the coin's turns take (Tim: "turn for 2.0").</summary>
    internal const double CoinTurnSeconds = 2.0;

    /// <summary>The seconds the coin holds still after its turns, before the thump (Tim: ".25 after turn ends stable").</summary>
    internal const double CoinStillSeconds = 0.25;

    private const double MarkRadius = 0.75;
    private const double TightFadeIn = 0.25;
    private const uint WalkSeed = 23;
    private readonly OrbGraph _graph;
    private readonly OrbGraph _shellGraph;
    private readonly int _coreRoutes;
    private readonly int _shellRoutes;
    private readonly OrbOpening _opening;
    private readonly OrbDegraded _degraded = OrbDegraded.Create();
    private readonly SeededRandom _walk = new(WalkSeed);
    private readonly Queue<int> _plannedLoops = new();
    private readonly HostSound _sound;
    private double _jitterAt = double.PositiveInfinity;
    private Func<bool?>? _release;
    private bool _released;
    private bool _holding;
    private int _heldMark;
    private bool _faster;
    private int _edge;
    private int _shellEdge;
    private double _shellClipStart;
    private int _coreRoute;
    private int _shellRoute;
    private int _loopSteps;
    private int _variation;
    private long _key;
    private double _stepStart;
    private double _clipStart;

    private BootShow(OrbMotion motion, HostSound sound)
    {
        _graph = motion.Graph;
        _shellGraph = motion.ShellGraph;
        _coreRoutes = motion.Core.Routes;
        _shellRoutes = motion.Shell.Routes;
        _opening = motion.Opening;
        _sound = sound;
        _edge = _graph.FindEdge(OrbClip.LeadIn);
        _shellEdge = _edge;
        PickRoutes();
    }

    /// <summary>Gets the mark's hold: the formed mark the loops play until the jitter.</summary>
    internal static OrbLook HoldLook => MarkLook(MarkFormed);

    /// <summary>Gets a value indicating whether the show has reached idle's end.</summary>
    internal bool Finished { get; private set; }

    /// <summary>Gets a value indicating whether Denice's readiness has reached the show.</summary>
    internal bool IsReady => Sound is not null;

    /// <summary>Gets the time the jitter starts, once ready has reached the show; otherwise positive infinity.</summary>
    internal double JitterAt => _jitterAt;

    /// <summary>Gets the sound the show plays; <see langword="null"/> before ready.</summary>
    internal HostSound? Sound { get; private set; }

    /// <summary>Gets the time the sound starts, its lead before the jitter, once ready has reached the show; otherwise positive infinity.</summary>
    internal double SoundAt { get; private set; } = double.PositiveInfinity;

    /// <summary>Gets a value indicating whether the orb is Degraded now (<see cref="OrbDegraded.Shown"/>).</summary>
    internal bool Degraded => _degraded.Shown;

    /// <summary>Creates the show with the embedded Inviting sound.</summary>
    /// <returns>The show, before its first frame.</returns>
    internal static BootShow Create() => Create(HostSound.Inviting);

    /// <summary>Creates the show with the given sound, playing the stored motion embedded in the app.</summary>
    /// <param name="sound">The sound played at the jitter, lined up on its cue.</param>
    /// <returns>The show, before its first frame.</returns>
    internal static BootShow Create(HostSound sound) => Create(OrbMotion.Stored, sound);

    /// <summary>Creates the show with the given sound over the given stored motion.</summary>
    /// <param name="motion">The orb's stored motion, whose boot clips the show plays.</param>
    /// <param name="sound">The sound played at the jitter, lined up on its cue.</param>
    /// <returns>The show, before its first frame.</returns>
    internal static BootShow Create(OrbMotion motion, HostSound sound)
    {
        ArgumentNullException.ThrowIfNull(motion);
        ArgumentNullException.ThrowIfNull(sound);
        return new BootShow(motion, sound);
    }

    /// <summary>
    /// Gets the orb's look at a time of the show on its own beats, with no hold: the approved animation's look (orb-startup.js
    /// lookAt) on the snapped beats, which the bake stores in the boot clips.
    /// </summary>
    /// <param name="t">The show's time in seconds.</param>
    /// <returns>The look.</returns>
    internal static OrbLook LookAt(double t)
    {
        if (t < JitterFrom)
        {
            return t < MarkFrom ? OrbLook.Tight with { Fade = Smooth(t / TightFadeIn) } : MarkLook(t);
        }

        return t < OpenFrom ? JitterLook(t) : OpenLook(t);
    }

    /// <summary>Follows the OS Reduce Motion setting (<see cref="MotionPreference"/>): off plays the faster mode.</summary>
    /// <param name="reduced">Whether Reduce Motion is on.</param>
    internal void FollowMotion(bool reduced) => _faster = !reduced;

    /// <summary>
    /// Denice is ready: the jitter starts at the first return to the mark that is a shared keyframe and leaves the sound its
    /// lead before it, the sound starts that lead before the jitter, and the mark loops until then are drawn now. Only the
    /// first call counts.
    /// </summary>
    /// <param name="seconds">The time ready reached the show.</param>
    /// <param name="release">
    /// What the jitter asks, at the return to the mark where it is due, before it starts: whether the start went online at
    /// that moment. No keeps the mark looping, so a start that did not commit never shows the thump. Pending (null), while the
    /// start's answer is still to come, holds the mark's finished pose and asks again for each frame: yes then starts the
    /// jitter from that frame, no loops the mark on.
    /// </param>
    internal void Ready(double seconds, Func<bool?> release)
    {
        ArgumentNullException.ThrowIfNull(release);
        if (IsReady)
        {
            return;
        }

        _release = release;

        Sound = _sound;
        OrbClip clip = _graph.Edges[_edge].Clip;
        double jitterAt = clip == OrbClip.LeadIn
            ? JitterFrom
            : _stepStart + (_loopSteps * OrbGraph.KeySeconds);
        long key = (long)Math.Round(jitterAt / OrbGraph.KeySeconds);

        // The warm-up, the last startup step, begins once Denice is ready and the coin has formed: its static (the sound's
        // lead) and the coin's turns and stillness all end at the thump, which lands on the first return to the mark that is
        // a shared keyframe and leaves them their time.
        double earliest = Math.Max(seconds, MarkFormed) + Math.Max(_sound.LeadSeconds, CoinTurnSeconds + CoinStillSeconds);
        while (jitterAt < earliest - 1e-9 || key % OrbGraph.SharedEvery != 0)
        {
            _plannedLoops.Enqueue(LoopStepsMin);
            jitterAt += LoopStepsMin * OrbGraph.KeySeconds;
            key += LoopStepsMin;
        }

        _jitterAt = jitterAt;
        SoundAt = jitterAt - _sound.LeadSeconds;
    }

    /// <summary>
    /// Withdraws the plan of a start's attempt that ended before the thump: the show is no longer ready, the mark loops on and
    /// the withdrawn release is never asked again, so the next <see cref="Ready"/> plans the next attempt's finish from its
    /// own moment. Once the jitter has started nothing is withdrawn.
    /// </summary>
    /// <returns>Whether the plan was withdrawn: false once the jitter has started.</returns>
    internal bool Withdraw()
    {
        if (_released)
        {
            return false;
        }

        _release = null;
        Sound = null;
        _plannedLoops.Clear();
        _jitterAt = double.PositiveInfinity;
        SoundAt = double.PositiveInfinity;
        return true;
    }

    /// <summary>
    /// Gets what the orb plays in a frame, recording the show's end when the jitter to start has played.
    /// </summary>
    /// <param name="seconds">The frame's time.</param>
    /// <returns>The pose: the stored step, each rig's route, the time into it and its look.</returns>
    internal OrbPose Advance(double seconds)
    {
        if (_holding)
        {
            Resume(seconds);
        }

        while (!_holding && seconds - _stepStart >= OrbGraph.KeySeconds - 1e-9)
        {
            _stepStart += OrbGraph.KeySeconds;
            _key++;
            Arrive();
        }

        // Held at the mark, a frame shows the mark's pose as it was when the hold began: the coin's turn finished, still.
        double at = _holding ? _stepStart : seconds;
        OrbClip clip = _graph.Edges[_edge].Clip;
        double into = at - _stepStart;

        // Each layer's share of the look, from its own place in its own walk: the core's activity, the mark and the jitter
        // from the core layer's; the shell's size, density, filaments and light from the shell layer's.
        OrbLook core = _opening.Look(clip, at - _clipStart);
        OrbLook shell = _opening.Look(_shellGraph.Edges[_shellEdge].Clip, at - _shellClipStart);
        OrbLook look = core with { Radius = shell.Radius, Density = shell.Density, Filaments = shell.Filaments, Fade = shell.Fade };
        return new OrbPose(look, _edge, _coreRoute, _shellRoute, into)
        {
            ShellEdge = _shellEdge,
            ClipSeconds = at - _clipStart,
            Variation = _variation,
            Key = _key,
            Faster = _faster,
            CoinTurns = CoinTurnsAt(at),
        };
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
        return pose with { Degraded = _degraded.Next(seconds, anyDown) };
    }

    /// <summary>
    /// Gets the coin's turns at a time: still until the warm-up's turns start, then evenly through <see cref="CoinTurns"/> full
    /// turns over <see cref="CoinTurnSeconds"/>, ending <see cref="CoinStillSeconds"/> before the thump, and still from there.
    /// </summary>
    /// <param name="seconds">The time.</param>
    /// <returns>The coin's turns, in full turns.</returns>
    internal double CoinTurnsAt(double seconds)
    {
        double from = _jitterAt - CoinStillSeconds - CoinTurnSeconds;
        return IsReady ? CoinTurns * Math.Clamp((seconds - from) / CoinTurnSeconds, 0, 1) : 0;
    }

    private static double Smooth(double x) => OrbLook.Smooth(x);

    private static double Mix(double from, double to, double u) => (from * (1 - u)) + (to * u);

    /// <summary>The mark beat: the core becomes the mark from frame 40 to the shared keyframe at 80, then holds.</summary>
    private static OrbLook MarkLook(double t)
    {
        double u = Smooth((t - MarkFrom) / (MarkFormed - MarkFrom));
        return OrbLook.Tight with { Radius = Mix(OrbLook.Tight.Radius, MarkRadius, u), Morph = u, Filaments = Mix(0.5, 0.1, u) };
    }

    /// <summary>The jitter beat: the orb switches on and the mark leaves by the shared keyframe at frame 140.</summary>
    private static OrbLook JitterLook(double t)
    {
        double k = (t - JitterFrom) / (OpenFrom - JitterFrom);
        return OrbLook.Tight with { Radius = MarkRadius, Filaments = 0.25 + (0.75 * k), Morph = 1 - Smooth(k), Jitter = 1 - (0.4 * k) };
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

    /// <summary>A step has reached its keyframe: the next step of the walk, and each rig's route for it.</summary>
    private void Arrive()
    {
        OrbEdge played = _graph.Edges[_edge];
        OrbEdge shellPlayed = _shellGraph.Edges[_shellEdge];
        int next = _edge + 1;
        bool chained = next < _graph.Edges.Length && _graph.Edges[next].Clip == played.Clip && _graph.Edges[next].From == played.To;
        if ((played.Clip is OrbClip.LeadIn or OrbClip.JitterToStart) && chained)
        {
            _edge = next;
        }
        else if (played.Clip == OrbClip.Loop && _loopSteps > 1)
        {
            _loopSteps--;
        }
        else if (played.Clip is OrbClip.LeadIn or OrbClip.Loop)
        {
            AtMark(played.To);
        }
        else
        {
            Finished |= played.Clip == OrbClip.JitterToStart;
            _edge = _graph.FindEdge(OrbClip.Idle, played.To);
            _clipStart = _stepStart;
        }

        ArriveShell(shellPlayed);
        PickRoutes();
    }

    /// <summary>
    /// The shell layer's step has reached its keyframe too: through the boot clips it takes the core's step (the two graphs'
    /// boot clips are the same), and from the end of the jitter to start it walks its own idle ring, apart from the core's.
    /// </summary>
    private void ArriveShell(OrbEdge played)
    {
        bool own = played.Clip == OrbClip.Idle || _graph.Edges[_edge].Clip == OrbClip.Idle;
        int next = own ? _shellGraph.FindEdge(OrbClip.Idle, played.To) : _edge;
        if (!own)
        {
            _shellClipStart = _clipStart;
        }

        _shellEdge = next;
    }

    /// <summary>
    /// The walk is back at the mark: the jitter starts if it is due and the start went online, the mark holds its finished
    /// pose while the start's answer is pending, otherwise the mark holds for one more loop.
    /// </summary>
    private void AtMark(int mark)
    {
        _clipStart = _stepStart;
        bool? answer = _stepStart >= _jitterAt - 1e-9 && _release is { } release ? release() : false;
        if (answer is true)
        {
            StartJitter(mark);
            return;
        }

        _edge = _graph.FindEdge(OrbClip.Loop, mark);
        if (answer is null)
        {
            _holding = true;
            _heldMark = mark;
            return;
        }

        _loopSteps = _plannedLoops.Count > 0 ? _plannedLoops.Dequeue() : PickLoop();
    }

    /// <summary>
    /// The mark held for a pending answer, asked again for this frame: once the start went online the jitter starts from this
    /// frame, the first that can show the thump, with no loop before it and none of it shortened; refused, or with the plan
    /// withdrawn, the mark loops on from where the hold began, on its own keyframes.
    /// </summary>
    private void Resume(double seconds)
    {
        bool? answer = _release is { } release ? release() : false;
        if (answer is null)
        {
            return;
        }

        _holding = false;
        if (answer is true)
        {
            _stepStart = seconds;
            _clipStart = seconds;
            StartJitter(_heldMark);
            _shellEdge = _edge;
            _shellClipStart = _clipStart;
            return;
        }

        _loopSteps = _plannedLoops.Count > 0 ? _plannedLoops.Dequeue() : PickLoop();
    }

    private void StartJitter(int mark)
    {
        _released = true;
        _edge = _graph.FindEdge(OrbClip.JitterToStart, mark);
        _variation = Pick(_opening.JitterVariations);
    }

    private void PickRoutes()
    {
        _coreRoute = Pick(_coreRoutes);
        _shellRoute = Pick(_shellRoutes);
    }

    private int PickLoop() => LoopStepsMin + Pick(LoopStepsMax - LoopStepsMin + 1);

    private int Pick(int count) => Math.Min(count - 1, (int)(_walk.Next() * count));
}
