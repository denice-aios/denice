// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.Desktop.Frames;

/// <summary>
/// The fog's stored motion (<see cref="OrbFogBake"/>): the flow's particles' trips from the core out to the crust, baked
/// ahead as lanes, so the app only plays them. Particles are interchangeable, so the fog's pose repeats every idle ring
/// (<see cref="Ring"/> frames) while the light keeps flowing outward: a lane is one particle's whole trip, and a new
/// particle sets off along it each ring, at the lane's own phase; at each keyframe every particle has moved one slot
/// (a keyframe's place) outward along its lane, and the one a ring behind takes its place, so each still takes its full
/// trip. A lane is stored the way a rig is: its places at the keyframes it passes, 10 frames apart, and between each two
/// its <see cref="Routes"/> routes of <see cref="OrbRig.Samples"/> samples; which route a step takes is drawn from the
/// seed and the step's keyframe, so the steps between the repeating keyframe poses differ from ring to ring. A lane's
/// path runs straight between its stored places, so its corners stay sharp (Tim: "can you make the mmore jagged and less
/// predicatble on their paths?"). The feeding heart's push is stored at each of the ring's keyframes and eased between
/// them. Each place holds x, y and z in the orb's units before the fog's turn, and the particle's thickness there, negative
/// where it has broken away from its stream. Used by one thread at a time.
/// </summary>
internal sealed class OrbFog
{
    /// <summary>The frames of one idle ring: the fog's pose repeats this often.</summary>
    internal const int Ring = OrbMotionBake.IdleKeys * OrbGraph.KeyFrames;

    /// <summary>The routes stored for each step of a lane.</summary>
    internal const int Routes = 2;

    /// <summary>The frames between two of a lane's stored places.</summary>
    internal const double Spacing = (double)OrbGraph.KeyFrames / (OrbRig.Samples + 1);

    /// <summary>The numbers stored for each place: x, y, z and the signed thickness.</summary>
    internal const int Channels = 4;

    private const int StepPlaces = 1 + (Routes * OrbRig.Samples);
    private const uint RouteSeed = 907;

    // The routes drawn for the keyframes, repeating after this many (11 minutes): looked up, not drawn, each place.
    private const int RouteKeys = 4096;
    private static readonly byte[] RouteOf = [.. Enumerable.Range(0, RouteKeys).Select(key => (byte)(SeededRandom.Mix(RouteSeed, (uint)key, 0) % Routes))];

    private readonly int[] _phase;
    private readonly int[] _frames;
    private readonly int[] _from;
    private readonly int[] _steps;
    private readonly int[] _first;
    private readonly float[] _places;
    private readonly float[] _landing;
    private readonly float[] _drive;

    private OrbFog(int[] phase, int[] frames, int[] from, int[] steps, float[] places, float[] landing, float[] drive)
    {
        _phase = phase;
        _frames = frames;
        _from = from;
        _steps = steps;
        _places = places;
        _landing = landing;
        _drive = drive;
        _first = new int[phase.Length];
        for (int lane = 1; lane < phase.Length; lane++)
        {
            _first[lane] = _first[lane - 1] + LanePlaces(steps[lane - 1]);
        }
    }

    /// <summary>Gets the lanes.</summary>
    internal int Lanes => _phase.Length;

    /// <summary>Gets each lane's phase: the frame of the ring its particles set off from the core.</summary>
    internal ReadOnlySpan<int> Phases => _phase;

    /// <summary>Gets each lane's trip: the frames from leaving the core to being taken in by the crust.</summary>
    internal ReadOnlySpan<int> Frames => _frames;

    /// <summary>Gets each lane's first stored place's age: the keyframe at or before its particle leaves the core, 0 or less.</summary>
    internal ReadOnlySpan<int> From => _from;

    /// <summary>Gets each lane's steps: the keyframe-to-keyframe stretches its stored places cover.</summary>
    internal ReadOnlySpan<int> Steps => _steps;

    /// <summary>Gets every lane's stored places, lane by lane: per step its keyframe place and each route's samples, then the last keyframe place.</summary>
    internal ReadOnlySpan<float> Places => _places;

    /// <summary>Gets each lane's landing: the direction, x, y and z, the crust takes its particles in at, before the fog's turn.</summary>
    internal ReadOnlySpan<float> Landings => _landing;

    /// <summary>Gets the feeding heart's push at each of the ring's keyframes.</summary>
    internal ReadOnlySpan<float> Drives => _drive;

    /// <summary>Creates the fog from its stored parts, checking that they line up.</summary>
    /// <param name="phase">Each lane's phase.</param>
    /// <param name="frames">Each lane's trip in frames.</param>
    /// <param name="from">Each lane's first stored place's age.</param>
    /// <param name="steps">Each lane's steps.</param>
    /// <param name="places">Every lane's stored places.</param>
    /// <param name="landing">Each lane's landing direction.</param>
    /// <param name="drive">The heart's push at each of the ring's keyframes.</param>
    /// <returns>The fog.</returns>
    /// <exception cref="InvalidDataException">The parts do not line up.</exception>
    internal static OrbFog Create(int[] phase, int[] frames, int[] from, int[] steps, float[] places, float[] landing, float[] drive)
    {
        ArgumentNullException.ThrowIfNull(phase);
        ArgumentNullException.ThrowIfNull(frames);
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(steps);
        ArgumentNullException.ThrowIfNull(places);
        ArgumentNullException.ThrowIfNull(landing);
        ArgumentNullException.ThrowIfNull(drive);
        int lanes = phase.Length;
        bool lined = lanes > 0 && frames.Length == lanes && from.Length == lanes && steps.Length == lanes && landing.Length == lanes * 3
            && drive.Length == OrbMotionBake.IdleKeys && Enumerable.Range(0, lanes).All(lane => Lines(phase[lane], frames[lane], from[lane], steps[lane]))
            && places.LongLength == steps.Sum(step => (long)LanePlaces(step)) * Channels;
        if (!lined)
        {
            throw new InvalidDataException("The orb's fog does not line up: its lanes and places disagree.");
        }

        return new OrbFog(phase, frames, from, steps, places, landing, drive);
    }

    /// <summary>Gets the stored places a lane of some steps holds.</summary>
    /// <param name="steps">The lane's steps.</param>
    /// <returns>The places.</returns>
    internal static int LanePlaces(int steps) => (steps * StepPlaces) + 1;

    /// <summary>Gets the route a step takes: drawn from the seed and the keyframe it leaves.</summary>
    /// <param name="key">The step's first keyframe, counted on the frame clock (frame / 10).</param>
    /// <returns>The route.</returns>
    internal static int Route(long key) => RouteOf[key & (RouteKeys - 1)];

    /// <summary>
    /// Gets the frame the last particle of a lane set off at, at or before a time of the frame clock; the ones before it
    /// set off a ring apart.
    /// </summary>
    /// <param name="lane">The lane.</param>
    /// <param name="frame">The time, in frames of the frame clock.</param>
    /// <returns>The frame it set off.</returns>
    internal long LastBorn(int lane, double frame) => _phase[lane] + (Ring * (long)Math.Floor((frame - _phase[lane]) / Ring));

    /// <summary>
    /// Gets where a particle of a lane is at an age of its trip: on its lane's stored places, the step's route between them.
    /// Before it leaves the core it is where it leaves; after its last place it stays there.
    /// </summary>
    /// <param name="lane">The lane.</param>
    /// <param name="born">The frame of the frame clock the particle set off.</param>
    /// <param name="age">Its age in frames.</param>
    /// <returns>The place.</returns>
    internal FogPlace Place(int lane, long born, double age)
    {
        float w = Read(lane, FirstKey(lane, born), age, out float x, out float y, out float z);
        return new FogPlace(x, y, z, Math.Abs(w), w < 0);
    }

    /// <summary>
    /// Reads a particle's ribbon from its lane: its places at its head's age and every <paramref name="step"/> frames before,
    /// as many as the spans hold, as <see cref="Place"/> gives each.
    /// </summary>
    /// <param name="lane">The lane.</param>
    /// <param name="born">The frame of the frame clock the particle set off.</param>
    /// <param name="head">Its age in frames.</param>
    /// <param name="step">The frames between two places of the ribbon.</param>
    /// <param name="places">The ribbon's places from its head: x, y, z and the thickness, each its own span, all as long.</param>
    /// <returns>Whether it has broken away from its stream at its head.</returns>
    internal bool Ribbon(int lane, long born, double head, double step, in RibbonSpans places)
    {
        long key = FirstKey(lane, born);
        bool stray = false;
        for (int place = 0; place < places.X.Length; place++)
        {
            float w = Read(lane, key, head - (place * step), out places.X[place], out places.Y[place], out places.Z[place]);
            places.Thickness[place] = Math.Abs(w);
            stray |= place == 0 && w < 0;
        }

        return stray;
    }

    /// <summary>Gets the frame of the ring a lane's particles are taken in by the crust at.</summary>
    /// <param name="lane">The lane.</param>
    /// <returns>The frame of the ring, 0 to <see cref="Ring"/>.</returns>
    internal int LandsAt(int lane) => (_phase[lane] + _frames[lane]) % Ring;

    /// <summary>
    /// Gets how hard the core pushes out its flow at a time of the frame clock: its stored push at the ring's keyframes,
    /// eased between them.
    /// </summary>
    /// <param name="frame">The time, in frames of the frame clock.</param>
    /// <returns>The push, about 1.</returns>
    internal double Drive(double frame)
    {
        double u = (((frame % Ring) + Ring) % Ring) / OrbGraph.KeyFrames;
        int key = (int)u;
        double s = u - key;
        int keys = OrbMotionBake.IdleKeys;
        double p0 = _drive[(key + keys - 1) % keys];
        double p1 = _drive[key % keys];
        double p2 = _drive[(key + 1) % keys];
        double p3 = _drive[(key + 2) % keys];
        return p1 + (0.5 * s * (p2 - p0 + (s * ((2 * p0) - (5 * p1) + (4 * p2) - p3 + (s * ((3 * (p1 - p2)) + p3 - p0))))));
    }

    private static bool Lines(int phase, int frames, int from, int steps) =>
        phase >= 0 && phase < Ring && frames > 0 && from <= 0 && from > -OrbGraph.KeyFrames && (phase + from) % OrbGraph.KeyFrames == 0
        && steps > 0 && from + (steps * OrbGraph.KeyFrames) >= frames - 1;

    /// <summary>The keyframe, counted on the frame clock, of a particle's first stored place.</summary>
    private long FirstKey(int lane, long born) => (born + _from[lane]) / OrbGraph.KeyFrames;

    /// <summary>
    /// A particle's place at an age of its trip: x, y and z, and its signed thickness returned. Its lane's stored places are
    /// the keyframes' and, between, the step's route's; the place runs straight between them.
    /// </summary>
    private float Read(int lane, long firstKey, double age, out float x, out float y, out float z)
    {
        double along = (Math.Clamp(age, 0, _frames[lane] - 1) - _from[lane]) / Spacing;
        int index = Math.Min((int)along, (_steps[lane] * (OrbRig.Samples + 1)) - 1);
        float s = (float)(along - index);
        int step = index / (OrbRig.Samples + 1);
        int sample = index - (step * (OrbRig.Samples + 1));
        int route = Route(firstKey + step);
        int at = _first[lane] + (step * StepPlaces);
        int a = (sample == 0 ? at : at + 1 + (route * OrbRig.Samples) + sample - 1) * Channels;
        int b = (sample == OrbRig.Samples ? at + StepPlaces : at + 1 + (route * OrbRig.Samples) + sample) * Channels;
        float[] places = _places;
        x = places[a] + ((places[b] - places[a]) * s);
        y = places[a + 1] + ((places[b + 1] - places[a + 1]) * s);
        z = places[a + 2] + ((places[b + 2] - places[a + 2]) * s);
        float wa = places[a + 3];
        float wb = places[b + 3];
        float w = Math.Abs(wa) + ((Math.Abs(wb) - Math.Abs(wa)) * s);
        return wa < 0 ? -w : w;
    }

    /// <summary>A place on a lane: x, y and z in the orb's units before the fog's turn, the thickness, and whether it has broken away.</summary>
    /// <param name="X">The x.</param>
    /// <param name="Y">The y, up.</param>
    /// <param name="Z">The z, toward the viewer.</param>
    /// <param name="Thickness">The particle's thickness.</param>
    /// <param name="Stray">Whether it has broken away from its stream.</param>
    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct FogPlace(float X, float Y, float Z, float Thickness, bool Stray);

    /// <summary>Where a ribbon's places are read into: x, y, z and the thickness, each its own span, all as long.</summary>
    /// <param name="x">The places' x.</param>
    /// <param name="y">The places' y.</param>
    /// <param name="z">The places' z.</param>
    /// <param name="thickness">The places' thickness.</param>
    [StructLayout(LayoutKind.Auto)]
    internal readonly ref struct RibbonSpans(Span<float> x, Span<float> y, Span<float> z, Span<float> thickness)
    {
        /// <summary>Gets the places' x.</summary>
        internal Span<float> X { get; } = x;

        /// <summary>Gets the places' y.</summary>
        internal Span<float> Y { get; } = y;

        /// <summary>Gets the places' z.</summary>
        internal Span<float> Z { get; } = z;

        /// <summary>Gets the places' thickness.</summary>
        internal Span<float> Thickness { get; } = thickness;
    }
}
