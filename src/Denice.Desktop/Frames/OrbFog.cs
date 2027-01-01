// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;

namespace Denice.Desktop.Frames;

/// <summary>
/// The orb's fog played from its stored lanes (<see cref="OrbFogLanes"/>, orb-planet.html's flow baked ahead of time): no
/// particle is simulated, each is read from where its lane has taken it. The fog's keyframes are the idle ring's, every
/// <see cref="OrbGraph.KeyFrames"/> frames of the frame clock, and its pose repeats every ring: at each keyframe every
/// particle has moved on along its lane and the one behind has taken its place, and between keyframes each follows its
/// lane's knots. Every other keyframe is shared with Degraded and every other expression, as the rigs' are, so any of them
/// can come in or go out there over the same fog. A frame finds the particles on their way (each lane's particles born at
/// its ring frame of this ring and the rings before, still short of the crust), the crust's recent landings, and the
/// core's push. There is one set of lanes, from the base design's flow: the faster mode, while the OS Reduce Motion setting
/// is off, plays the same paths <see cref="FasterPace"/> times as fast, so both modes ship one set. A particle's ribbon is its place now and its knots behind it, <see cref="Places"/> in all, read straight
/// from the lane's 16-bit knots. Positions are in the orb's units, before the fog's turn. Every buffer is kept from frame
/// to frame: <see cref="MoveToTick"/> and <see cref="Trail(int, Span{float}, Span{float}, Span{float}, Span{float})"/> are
/// [AllocationFree], and DN0118 checks them and everything they call. It is moved by one thread at a time; between moves, any number of threads may
/// read its ribbons at once, each into its own window (<see cref="WindowLength"/>).
/// </summary>
internal sealed class OrbFog
{
    /// <summary>How many times as fast the faster mode plays the fog's paths.</summary>
    internal const int FasterPace = 2;

    /// <summary>The frames between the places along a ribbon behind its head: every knot, or every few.</summary>
    internal const int PlaceFrames = OrbFogLanes.KnotFrames * Stride;

    /// <summary>The places along each particle's ribbon: its place now, then a knot every <see cref="PlaceFrames"/> frames behind.</summary>
    internal const int Places = 1 + (OrbFlow.Trail / PlaceFrames);

    /// <summary>The floats a window that a ribbon is read through holds: its knots, every channel of each.</summary>
    internal const int WindowLength = (((Places - 1) * Stride) + 2) * OrbFogLanes.Channels;

    // The knots from one ribbon place to the next.
    private const int Stride = 2;

    private const long LandingTicks = (long)(OrbFlow.LandingSeconds * OrbOpening.FramesPerSecond);

    private readonly OrbFogLanes _lanes;
    private readonly int[] _lane;
    private readonly int[] _age;
    private readonly int[] _landLane;
    private readonly long[] _landTick;
    private readonly float[] _window = new float[WindowLength];
    private long _tick = long.MinValue;
    private int _count;
    private int _landings;

    private OrbFog(OrbFogLanes lanes)
    {
        _lanes = lanes;
        Copies = MostCopies(lanes);
        int most = lanes.MostAlive;
        _lane = new int[most];
        _age = new int[most];
        int landings = lanes.Count * (int)((LandingTicks / OrbFogLanes.RingFrames) + 1);
        _landLane = new int[landings];
        _landTick = new long[landings];
    }

    /// <summary>Gets the most particles on their way at once.</summary>
    internal int MostAlive => _lane.Length;

    /// <summary>Gets the most particles one lane holds at once: a particle's own number is its lane's times this, and which.</summary>
    internal int Copies { get; }

    /// <summary>Gets the tick the fog stands at, or <see cref="long.MinValue"/> before its first.</summary>
    internal long Tick => _tick;

    /// <summary>Gets how many times as fast as the frame clock the fog's clock runs: 1, or <see cref="FasterPace"/> in the faster mode.</summary>
    internal int Pace { get; private set; } = 1;

    /// <summary>Gets the lanes now playing.</summary>
    internal OrbFogLanes Lanes => _lanes;

    /// <summary>Gets the particles on their way at the fog's tick.</summary>
    internal int Count => _count;

    /// <summary>Gets the crust's landings within <see cref="OrbFlow.LandingSeconds"/> of the fog's tick.</summary>
    internal int Landings => _landings;

    /// <summary>Creates the fog over the stored motion embedded in the app.</summary>
    /// <param name="motion">The stored motion.</param>
    /// <returns>The fog, before its first tick.</returns>
    internal static OrbFog Create(OrbMotion motion)
    {
        ArgumentNullException.ThrowIfNull(motion);
        return new OrbFog(motion.Fog);
    }

    /// <summary>Gets the frames behind the place now of a particle of an age that a place of its ribbon lies.</summary>
    /// <param name="age">How many frames the particle has been on its way.</param>
    /// <param name="place">The place along its ribbon.</param>
    /// <returns>The frames.</returns>
    internal static int FramesBehindAt(int age, int place) =>
        place == 0 ? 0 : (place * PlaceFrames) - ((OrbFogLanes.KnotFrames - (age % OrbFogLanes.KnotFrames)) % OrbFogLanes.KnotFrames);

    /// <summary>Moves the fog to a time of the frame clock.</summary>
    /// <param name="seconds">The frame clock's time.</param>
    /// <param name="faster">Whether the faster mode plays: the OS Reduce Motion setting is off.</param>
    internal void MoveTo(double seconds, bool faster) => MoveToTick(OrbFlow.TickAt(seconds) * (faster ? FasterPace : 1), faster);

    /// <summary>
    /// Moves the fog to a tick of its own clock, which runs <see cref="Pace"/> times as fast as the frame clock: the particles
    /// on their way there and the crust's recent landings.
    /// </summary>
    /// <param name="tick">The tick of the fog's clock.</param>
    /// <param name="faster">Whether the faster mode plays.</param>
    [AllocationFree]
    internal void MoveToTick(long tick, bool faster)
    {
        tick = Math.Max(0, tick);
        Pace = faster ? FasterPace : 1;
        if (tick == _tick)
        {
            return;
        }

        OrbFogLanes lanes = _lanes;
        _tick = tick;
        _count = 0;
        _landings = 0;
        ReadOnlySpan<int> births = lanes.Births;
        for (int lane = 0; lane < lanes.Count; lane++)
        {
            int taken = lanes.TakenAge(lane);
            for (long age = Ring(tick - births[lane]); age < taken; age += OrbFogLanes.RingFrames)
            {
                _lane[_count] = lane;
                _age[_count++] = (int)age;
            }

            for (long since = Ring(tick - births[lane] - taken); since < LandingTicks; since += OrbFogLanes.RingFrames)
            {
                _landLane[_landings] = lane;
                _landTick[_landings++] = tick - since;
            }
        }
    }

    /// <summary>Gets a particle's lane.</summary>
    /// <param name="particle">The particle, one of <see cref="Count"/>.</param>
    /// <returns>The lane.</returns>
    internal int Lane(int particle) => _lane[particle];

    /// <summary>Gets how many frames a particle has been on its way.</summary>
    /// <param name="particle">The particle.</param>
    /// <returns>The frames since it left the core.</returns>
    internal int Age(int particle) => _age[particle];

    /// <summary>Gets a particle's own number, the same every frame of its trip: its lane's, and which of the lane's it is.</summary>
    /// <param name="particle">The particle.</param>
    /// <returns>The number.</returns>
    internal int Id(int particle) => (_lane[particle] * Copies) + (_age[particle] / OrbFogLanes.RingFrames);

    /// <summary>Gets whether a particle has broken away from its stream.</summary>
    /// <param name="particle">The particle.</param>
    /// <returns>Whether it strays.</returns>
    internal bool Stray(int particle)
    {
        int stray = _lanes.Strays[_lane[particle]];
        return stray >= 0 && _age[particle] >= stray * OrbFogLanes.KnotFrames;
    }

    /// <summary>Gets a landing on the crust: where its particle was taken in, before the fog's turn, and its tick.</summary>
    /// <param name="landing">The landing, one of <see cref="Landings"/>.</param>
    /// <param name="tick">The tick it landed.</param>
    /// <returns>Its direction from the centre, a unit vector: x, y and z.</returns>
    internal ReadOnlySpan<float> Landing(int landing, out long tick)
    {
        tick = _landTick[landing];
        return _lanes.Landing(_landLane[landing]);
    }

    /// <summary>Gets how hard the core is pushing now: the ring's stored push at the fog's tick.</summary>
    /// <returns>The drive, 1 on average.</returns>
    internal double Drive() => _lanes.Push[(int)Ring(_tick)];

    /// <summary>
    /// Reads a particle's ribbon: its place now, between the two knots about it, then the knots behind it, newest first,
    /// each the lane's first knot once the ribbon reaches back past its birth.
    /// </summary>
    /// <param name="particle">The particle.</param>
    /// <param name="x">The x of each of the ribbon's <see cref="Places"/> places.</param>
    /// <param name="y">The y of each place.</param>
    /// <param name="z">The z of each place.</param>
    /// <param name="width">The width at each place.</param>
    [AllocationFree]
    internal void Trail(int particle, Span<float> x, Span<float> y, Span<float> z, Span<float> width) => Trail(particle, x, y, z, width, _window);

    /// <summary>
    /// Reads a particle's ribbon as <see cref="Trail(int, Span{float}, Span{float}, Span{float}, Span{float})"/> does,
    /// through a window of the caller's: so threads, each with its own window, can read their own particles at once.
    /// </summary>
    /// <param name="particle">The particle.</param>
    /// <param name="x">The x of each of the ribbon's <see cref="Places"/> places.</param>
    /// <param name="y">The y of each place.</param>
    /// <param name="z">The z of each place.</param>
    /// <param name="width">The width at each place.</param>
    /// <param name="window">The calling thread's own window, <see cref="WindowLength"/> floats.</param>
    [AllocationFree]
    internal void Trail(int particle, Span<float> x, Span<float> y, Span<float> z, Span<float> width, Span<float> window)
    {
        const int Channels = OrbFogLanes.Channels;
        const int Knot = OrbFogLanes.KnotFrames;
        int age = _age[particle];
        int top = (age + Knot - 1) / Knot;
        int low = Math.Max(0, top - ((Places - 1) * Stride));
        OrbPacked.Widen(_lanes.Knots.Slice((_lanes.Start(_lane[particle]) + low) * Channels, (top - low + 1) * Channels), _lanes.Scale, window);
        int head = (top - low) * Channels;
        float share = (float)(age % Knot) / Knot;
        int before = share > 0 ? head - Channels : head;
        x[0] = window[head] + ((window[before] - window[head]) * (1 - share));
        y[0] = window[head + 1] + ((window[before + 1] - window[head + 1]) * (1 - share));
        z[0] = window[head + 2] + ((window[before + 2] - window[head + 2]) * (1 - share));
        width[0] = window[head + 3] + ((window[before + 3] - window[head + 3]) * (1 - share));
        for (int place = 1; place < Places; place++)
        {
            int at = (Math.Max(0, top - (place * Stride)) - low) * Channels;
            x[place] = window[at];
            y[place] = window[at + 1];
            z[place] = window[at + 2];
            width[place] = window[at + 3];
        }
    }

    /// <summary>Gets the frames behind a particle's place now that each place of its ribbon lies.</summary>
    /// <param name="particle">The particle.</param>
    /// <param name="place">The place along its ribbon.</param>
    /// <returns>The frames.</returns>
    internal int FramesBehind(int particle, int place) => FramesBehindAt(_age[particle], place);

    private static long Ring(long frames) => ((frames % OrbFogLanes.RingFrames) + OrbFogLanes.RingFrames) % OrbFogLanes.RingFrames;

    private static int MostCopies(OrbFogLanes lanes)
    {
        int most = 0;
        for (int lane = 0; lane < lanes.Count; lane++)
        {
            most = Math.Max(most, (lanes.TakenAge(lane) / OrbFogLanes.RingFrames) + 1);
        }

        return most;
    }
}
