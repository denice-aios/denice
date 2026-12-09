// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Frames;

/// <summary>
/// Bakes the fog's stored motion (<see cref="OrbFog"/>) ahead of time from the flow (<see cref="OrbFlow"/>), with its
/// fixed seed: the flow is run once for each mode, and every particle born during one ring of the idle keyframes, from
/// <see cref="From"/>, has its whole trip recorded frame by frame (<see cref="Record"/>), from its birth at the core to its
/// landing on the crust. Each trip becomes a lane, played again every ring from its own frame of the ring. The recorded
/// places are then stored as keyframes and routes: each lane's place at every keyframe its trip passes, exactly, and each
/// step between two keyframes as its weights over <see cref="Motions"/> shared motions (<see cref="OrbBasis"/>), fitted to
/// every step's wander from the straight way between its keyframes. The core's push over the ring is the flow's, eased so
/// the ring's end meets its start.
/// </summary>
internal static class OrbFogBake
{
    /// <summary>The shared motions every lane's steps are made from.</summary>
    internal const int Motions = 2;

    /// <summary>
    /// The flow's frame where the recorded ring begins: well after the flow's start, so every trip is a whole one, and at a
    /// ring whose births keep as many particles on their way as the flow does over a long run (about 3,500 of its 4,000,
    /// measured over 100 s) and whose push at its end meets its push at its start.
    /// </summary>
    internal const long From = 920;

    private const int Between = OrbGraph.KeyFrames - 1;

    /// <summary>Bakes the fog's stored motion.</summary>
    /// <returns>The fog.</returns>
    internal static OrbFog Bake() => Bake(Record(faster: false), Record(faster: true), Motions);

    /// <summary>Stores recorded trips as the fog's lanes, over a number of shared motions.</summary>
    /// <param name="lanes">The base design's recorded trips.</param>
    /// <param name="faster">The faster mode's recorded trips.</param>
    /// <param name="motions">The shared motions.</param>
    /// <returns>The fog.</returns>
    internal static OrbFog Bake(Recorded lanes, Recorded faster, int motions)
    {
        ArgumentNullException.ThrowIfNull(lanes);
        ArgumentNullException.ThrowIfNull(faster);
        float[] keys = Keys(lanes);
        float[] fasterKeys = Keys(faster);
        float[] wanders = Wanders(lanes, keys);
        float[] fasterWanders = Wanders(faster, fasterKeys);
        OrbBasis basis = OrbBasis.Fit([.. wanders, .. fasterWanders], Between, motions);
        return OrbFog.Create(basis, Lanes(basis, lanes, keys, wanders), Lanes(basis, faster, fasterKeys, fasterWanders), lanes.Drive);
    }

    /// <summary>
    /// Runs the flow for a mode and records every trip that begins in the ring from <see cref="From"/>: its birth's frame of
    /// the ring, its frames, where it breaks away, and its place (x, y, z and width) at every frame from its birth to its
    /// landing; and the core's push over the ring.
    /// </summary>
    /// <param name="faster">Whether the faster mode plays.</param>
    /// <returns>The recorded trips.</returns>
    internal static Recorded Record(bool faster)
    {
        OrbFlow flow = OrbFlow.Create();
        var trips = new List<Trip>();
        var open = new Dictionary<int, Trip>();
        var drive = new float[OrbFog.RingFrames];
        Span<double> landed = stackalloc double[3];
        for (long tick = From; tick < From + OrbFog.RingFrames || open.Count > 0; tick++)
        {
            flow.MoveToTick(tick, faster);
            if (tick < From + OrbFog.RingFrames)
            {
                drive[tick - From] = (float)flow.Drive();
            }

            int head = flow.Head;
            for (int particle = 0; particle < OrbFlow.Count; particle++)
            {
                if (flow.Alive(particle) && flow.Age(particle) < OrbFlow.TickSeconds / 2 && tick < From + OrbFog.RingFrames)
                {
                    var trip = new Trip((int)(tick - From));
                    open[particle] = trip;
                    trips.Add(trip);
                }

                if (!open.TryGetValue(particle, out Trip? recording))
                {
                    continue;
                }

                int at = ((particle * OrbFlow.Trail) + head) * OrbFogLanes.Channels;
                if (flow.Alive(particle))
                {
                    recording.Add(flow.Places.Slice(at, OrbFogLanes.Channels), flow.Stray(particle));
                    continue;
                }

                flow.Landed(particle, landed, out _);
                double radius = flow.Radius(particle);
                recording.Land([(float)(landed[0] * radius), (float)(landed[1] * radius), (float)(landed[2] * radius), recording.LastWidth]);
                open.Remove(particle);
            }
        }

        // The push, eased so the ring's last frame leads into its first.
        float gap = drive[0] - drive[^1];
        for (int frame = 0; frame < drive.Length; frame++)
        {
            drive[frame] += gap * frame / drive.Length;
        }

        return new Recorded([.. trips], drive);
    }

    /// <summary>Gets a trip's recorded place at a frame of its trip, held to its birth and its landing.</summary>
    private static ReadOnlySpan<float> At(Trip trip, int frame) =>
        trip.Places.AsSpan(Math.Clamp(frame, 0, trip.Frames) * OrbFogLanes.Channels, OrbFogLanes.Channels);

    /// <summary>Every lane's keyframe places: its recorded place at every keyframe its trip passes.</summary>
    private static float[] Keys(Recorded recorded)
    {
        var keys = new List<float>();
        foreach (Trip trip in recorded.Trips)
        {
            int first = trip.Born % OrbGraph.KeyFrames;
            for (int key = 0; key < OrbFogLanes.KeyCount(trip.Born, trip.Frames); key++)
            {
                keys.AddRange(At(trip, (key * OrbGraph.KeyFrames) - first));
            }
        }

        return [.. keys];
    }

    /// <summary>
    /// Every step's wanders: for each lane's step and each channel, its recorded place at the frames between the step's
    /// keyframes less the straight way between them.
    /// </summary>
    private static float[] Wanders(Recorded recorded, float[] keys)
    {
        var wanders = new List<float>();
        int key = 0;
        foreach (Trip trip in recorded.Trips)
        {
            int first = trip.Born % OrbGraph.KeyFrames;
            int count = OrbFogLanes.KeyCount(trip.Born, trip.Frames);
            for (int step = 0; step + 1 < count; step++, key++)
            {
                for (int channel = 0; channel < OrbFogLanes.Channels; channel++)
                {
                    float from = keys[(key * OrbFogLanes.Channels) + channel];
                    float to = keys[((key + 1) * OrbFogLanes.Channels) + channel];
                    for (int within = 1; within < OrbGraph.KeyFrames; within++)
                    {
                        float share = (float)within / OrbGraph.KeyFrames;
                        float straight = from + ((to - from) * share);
                        wanders.Add(At(trip, (step * OrbGraph.KeyFrames) + within - first)[channel] - straight);
                    }
                }
            }

            key++;
        }

        return [.. wanders];
    }

    /// <summary>A mode's lanes: its trips' keyframes, and each step's weights over the shared motions.</summary>
    private static OrbFogLanes Lanes(OrbBasis basis, Recorded recorded, float[] keys, float[] wanders)
    {
        int rows = wanders.Length / Between;
        var weights = new float[rows * basis.Count];
        Span<float> weight = stackalloc float[basis.Count];
        for (int row = 0; row < rows; row++)
        {
            basis.Weigh(wanders.AsSpan(row * Between, Between), weight);
            int step = row / OrbFogLanes.Channels;
            int channel = row % OrbFogLanes.Channels;
            for (int curve = 0; curve < basis.Count; curve++)
            {
                weights[(((step * basis.Count) + curve) * OrbFogLanes.Channels) + channel] = weight[curve];
            }
        }

        Trip[] trips = recorded.Trips;
        return OrbFogLanes.Create(
            basis,
            [.. trips.Select(trip => trip.Born)],
            [.. trips.Select(trip => trip.Frames)],
            [.. trips.Select(trip => trip.Strays)],
            keys,
            weights);
    }

    /// <summary>The trips one run of the flow recorded, and the core's push over the ring.</summary>
    /// <param name="Trips">The trips.</param>
    /// <param name="Drive">The push at each frame of the ring.</param>
    internal sealed record Recorded(Trip[] Trips, float[] Drive);

    /// <summary>One recorded trip: its birth's frame of the ring, and its places from its birth to its landing.</summary>
    internal sealed class Trip
    {
        private readonly List<float> _places = [];
        private float[]? _landed;

        /// <summary>Initializes a new instance of the <see cref="Trip"/> class.</summary>
        /// <param name="born">The birth's frame of the ring.</param>
        internal Trip(int born)
        {
            Born = born;
            Strays = int.MaxValue;
        }

        /// <summary>Gets the birth's frame of the ring.</summary>
        internal int Born { get; }

        /// <summary>Gets the frames from its birth to its landing.</summary>
        internal int Frames => (_places.Count / OrbFogLanes.Channels) - (_landed is null ? 0 : 1);

        /// <summary>Gets the frame of its trip where it breaks away, or past its trip.</summary>
        internal int Strays { get; private set; }

        /// <summary>Gets its places, x, y, z and width, at every frame of its trip and at its landing.</summary>
        internal float[] Places => _landed ?? [.. _places];

        /// <summary>Gets its width at its last place.</summary>
        internal float LastWidth => _places[^1];

        /// <summary>Records its place at the next frame of its trip.</summary>
        /// <param name="place">The place.</param>
        /// <param name="stray">Whether it has broken away by then.</param>
        internal void Add(ReadOnlySpan<float> place, bool stray)
        {
            if (stray && Strays == int.MaxValue)
            {
                Strays = Frames;
            }

            foreach (float value in place)
            {
                _places.Add(value);
            }
        }

        /// <summary>Records its landing, where the crust takes it in.</summary>
        /// <param name="place">The landing's place.</param>
        internal void Land(ReadOnlySpan<float> place)
        {
            Add(place, stray: false);
            _landed = [.. _places];
            if (Strays == int.MaxValue)
            {
                Strays = Frames + 1;
            }
        }
    }
}
