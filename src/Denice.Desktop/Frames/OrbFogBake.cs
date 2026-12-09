// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Frames;

/// <summary>
/// Bakes the fog's lanes (<see cref="OrbFog"/>) ahead of time from the flow (<see cref="OrbFlow"/>): the flow runs until it
/// is under way, and of its rings the one whose births are the median of <see cref="Rings"/> is taken, so the fog holds
/// as many particles as the flow does on average; every particle that sets off from the core during that ring is
/// followed, frame by frame, to the crust, and its trip becomes a lane with its phase in the ring. A lane keeps the
/// particle's own way through the drifting currents, so its ribbon curves as the flow's did; a frame of the fog shows the
/// young particles of one ring of the flow, the older ones of the ring after it, and so on. Each lane is stored at the
/// keyframes it passes and, between each two, on <see cref="OrbFog.Routes"/> routes of <see cref="OrbRig.Samples"/>
/// samples: the first the particle's own way, each other bowed a little away from it sideways at random, as the rigs'
/// routes are. The heart's push is stored at each of the ring's keyframes. Seeded, in the base design (each particle's
/// sudden changes at most 3 a second), so the same bake every time. Stored at half precision, which the bake keeps.
/// </summary>
internal static class OrbFogBake
{
    // Under way after 10 s of the flow; the rings from there are weighed.
    private const int FirstRing = 6;
    private const int Rings = 24;
    private const double Bow = 0.2;
    private const uint BowSeed = 911;

    /// <summary>Bakes the fog's lanes.</summary>
    /// <returns>The fog.</returns>
    internal static OrbFog Bake()
    {
        long start = MedianRing() * OrbFog.Ring;
        OrbFlow flow = OrbFlow.Create();
        var trips = new List<Trip>();
        var following = new Trip?[OrbFlow.Count];
        bool[] wasAlive = new bool[OrbFlow.Count];
        float[] drive = new float[OrbMotionBake.IdleKeys];
        Span<double> landed = stackalloc double[3];
        int open = 0;
        for (long tick = 0; tick < start || open > 0 || tick < start + OrbFog.Ring; tick++)
        {
            flow.MoveToTick(tick, faster: false);
            if (tick >= start && tick < start + OrbFog.Ring && (tick - start) % OrbGraph.KeyFrames == 0)
            {
                drive[(tick - start) / OrbGraph.KeyFrames] = Stored(flow.Drive());
            }

            ReadOnlySpan<float> places = flow.Places;
            int head = flow.Head;
            for (int particle = 0; particle < OrbFlow.Count; particle++)
            {
                bool alive = flow.Alive(particle);
                if (alive && !wasAlive[particle] && tick >= start && tick < start + OrbFog.Ring)
                {
                    following[particle] = new Trip((int)(tick - start));
                    open++;
                }

                if (following[particle] is { } trip)
                {
                    if (alive)
                    {
                        int at = ((particle * OrbFlow.Trail) + head) * 4;
                        trip.Keep(places[at], places[at + 1], places[at + 2], places[at + 3] * (flow.Stray(particle) ? -1 : 1));
                    }
                    else
                    {
                        flow.Landed(particle, landed, out _);
                        trip.Land(landed);
                        trips.Add(trip);
                        following[particle] = null;
                        open--;
                    }
                }

                wasAlive[particle] = alive;
            }
        }

        return Lanes(trips, drive);
    }

    /// <summary>The ring, among <see cref="Rings"/> from <see cref="FirstRing"/>, whose births are the median.</summary>
    private static int MedianRing()
    {
        OrbFlow flow = OrbFlow.Create();
        int[] births = new int[Rings];
        bool[] wasAlive = new bool[OrbFlow.Count];
        for (long tick = 0; tick < (FirstRing + Rings) * (long)OrbFog.Ring; tick++)
        {
            flow.MoveToTick(tick, faster: false);
            for (int particle = 0; particle < OrbFlow.Count; particle++)
            {
                bool alive = flow.Alive(particle);
                int ring = (int)(tick / OrbFog.Ring) - FirstRing;
                if (alive && !wasAlive[particle] && ring >= 0)
                {
                    births[ring]++;
                }

                wasAlive[particle] = alive;
            }
        }

        int median = births.Order().ElementAt(Rings / 2);
        return FirstRing + Array.IndexOf(births, median);
    }

    private static float Stored(double value) => (float)(Half)value;

    private static OrbFog Lanes(List<Trip> trips, float[] drive)
    {
        int lanes = trips.Count;
        int[] phase = new int[lanes];
        int[] frames = new int[lanes];
        int[] from = new int[lanes];
        int[] steps = new int[lanes];
        float[] landing = new float[lanes * 3];
        var places = new List<float>();
        Span<float> place = stackalloc float[OrbFog.Channels];
        Span<float> next = stackalloc float[OrbFog.Channels];
        Span<double> bow = stackalloc double[3];
        for (int lane = 0; lane < lanes; lane++)
        {
            Trip trip = trips[lane];
            phase[lane] = trip.Phase;
            frames[lane] = trip.Frames;
            int first = (OrbGraph.KeyFrames - (trip.Phase % OrbGraph.KeyFrames)) % OrbGraph.KeyFrames;
            from[lane] = first > 0 ? first - OrbGraph.KeyFrames : 0;
            steps[lane] = Math.Max(1, (int)Math.Ceiling((trip.Frames - 1 - from[lane]) / (double)OrbGraph.KeyFrames));
            for (int axis = 0; axis < 3; axis++)
            {
                landing[(lane * 3) + axis] = Stored(trip.Landing[axis]);
            }

            var random = new SeededRandom(SeededRandom.Mix(BowSeed, (uint)lane, 0));
            for (int step = 0; step < steps[lane]; step++)
            {
                double key = from[lane] + (step * OrbGraph.KeyFrames);
                trip.At(key, place);
                trip.At(key + OrbGraph.KeyFrames, next);
                Add(places, place);
                for (int route = 0; route < OrbFog.Routes; route++)
                {
                    Sideways(random, place, next, bow);
                    double reach = route == 0 ? 0 : Bow * Math.Sqrt(Distance2(place, next)) * (0.5 + (0.5 * random.Next()));
                    for (int sample = 1; sample <= OrbRig.Samples; sample++)
                    {
                        trip.At(key + (sample * OrbFog.Spacing), next);
                        double sideways = reach * Math.Sin(Math.PI * sample / (OrbRig.Samples + 1));
                        for (int axis = 0; axis < 3; axis++)
                        {
                            next[axis] += (float)(bow[axis] * sideways);
                        }

                        Add(places, next);
                    }

                    trip.At(key + OrbGraph.KeyFrames, next);
                }
            }

            trip.At(from[lane] + (steps[lane] * OrbGraph.KeyFrames), place);
            Add(places, place);
        }

        return OrbFog.Create(phase, frames, from, steps, [.. places], landing, drive);
    }

    private static void Add(List<float> places, ReadOnlySpan<float> place)
    {
        foreach (float value in place)
        {
            places.Add(Stored(value));
        }
    }

    private static double Distance2(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        double dx = b[0] - a[0];
        double dy = b[1] - a[1];
        double dz = b[2] - a[2];
        return (dx * dx) + (dy * dy) + (dz * dz);
    }

    /// <summary>A random direction square to a step, its length 1.</summary>
    private static void Sideways(SeededRandom random, ReadOnlySpan<float> from, ReadOnlySpan<float> to, Span<double> into)
    {
        double travel2 = Distance2(from, to);
        for (int axis = 0; axis < 3; axis++)
        {
            into[axis] = random.NextCentered();
        }

        if (travel2 > 1e-12)
        {
            double along = (((to[0] - from[0]) * into[0]) + ((to[1] - from[1]) * into[1]) + ((to[2] - from[2]) * into[2])) / travel2;
            for (int axis = 0; axis < 3; axis++)
            {
                into[axis] -= along * (to[axis] - from[axis]);
            }
        }

        double length = Math.Sqrt((into[0] * into[0]) + (into[1] * into[1]) + (into[2] * into[2]));
        for (int axis = 0; axis < 3; axis++)
        {
            into[axis] /= Math.Max(length, 1e-9);
        }
    }

    /// <summary>One particle's trip, frame by frame from leaving the core: its places and signed thickness, and its landing.</summary>
    private sealed class Trip(int phase)
    {
        private readonly List<float> _places = [];

        internal int Phase => phase;

        internal int Frames => _places.Count / OrbFog.Channels;

        internal double[] Landing { get; } = new double[3];

        internal void Keep(float x, float y, float z, float w) => _places.AddRange([x, y, z, w]);

        internal void Land(ReadOnlySpan<double> direction) => direction.CopyTo(Landing);

        /// <summary>The trip's place at an age in frames, straight between its frames; before it leaves and after its last frame it stays.</summary>
        internal void At(double age, Span<float> into)
        {
            double clamped = Math.Clamp(age, 0, Frames - 1);
            int a = Math.Min((int)clamped, Frames - 1);
            int b = Math.Min(a + 1, Frames - 1);
            double s = clamped - a;
            for (int channel = 0; channel < OrbFog.Channels; channel++)
            {
                float va = _places[(a * OrbFog.Channels) + channel];
                float vb = _places[(b * OrbFog.Channels) + channel];

                // The thickness's sign (broken away) is not eased: it changes at the nearer frame.
                float nearer = s < 0.5 ? va : vb;
                into[channel] = channel == 3 && (va < 0) != (vb < 0) ? nearer : (float)(va + ((vb - va) * s));
            }
        }
    }
}
