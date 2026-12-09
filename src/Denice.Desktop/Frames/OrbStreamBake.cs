// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Frames;

/// <summary>
/// Bakes the fog's stream paths (<see cref="OrbStreams"/>) ahead of time from the approved flow (<see cref="OrbFlow"/>):
/// the flow is played from its seed, and the first <see cref="StreamCount"/> particles born at the very centre after its
/// start each give one stream, their whole way out to where the crust takes them in, with their width at each place and
/// where they break away from their current. Each way is stretched or squeezed a little, never more than half a slot, so
/// that it is a whole number of keyframe steps long, and kept at <see cref="OrbStreams.PointsPerSlot"/> points a step.
/// Each stream carries one label of the idle ring's, drawn so that more particles leave the core at some keyframes of the
/// ring than at others: the feeding heart's push (<see cref="RingPush"/>).
/// </summary>
internal static class OrbStreamBake
{
    /// <summary>The streams baked for each mode.</summary>
    internal const int StreamCount = 1800;

    private const uint LabelSeed = 41;
    private const int Labels = OrbMotionBake.IdleKeys;

    /// <summary>
    /// Gets how hard the core pushes out its flow at a keyframe of the idle ring, as the flow's push (<see cref="OrbFlow.Push"/>)
    /// but with three waves that each repeat within the ring, so the ring's surges come at uneven keyframes and repeat with it.
    /// </summary>
    /// <param name="label">The ring's keyframe.</param>
    /// <returns>The push, at least 0.15.</returns>
    internal static double RingPush(int label)
    {
        double turn = 2 * Math.PI * label / Labels;
        double urge = (0.5 * Math.Sin(turn + 1)) + (0.35 * Math.Sin((2 * turn) + 2)) + (0.3 * Math.Sin((3 * turn) + 0.5));
        return Math.Max(0.15, 1 + (0.75 * urge));
    }

    /// <summary>Bakes one mode's streams.</summary>
    /// <param name="faster">Whether the faster mode's: its flow changes at the design's own moments.</param>
    /// <returns>The streams.</returns>
    internal static OrbStreams Bake(bool faster)
    {
        List<Way> ways = Record(faster);
        var random = new SeededRandom(LabelSeed + (faster ? 1u : 0u));
        double[] push = [.. Enumerable.Range(0, Labels).Select(RingPush)];
        double total = push.Sum();
        var streams = new short[ways.Count * OrbStreams.StreamValues];
        var points = new List<short>();
        for (int stream = 0; stream < ways.Count; stream++)
        {
            Way way = ways[stream];
            int slots = Math.Max(1, (int)Math.Round((double)(way.Places.Count - 1) / OrbGraph.KeyFrames));
            int strayFrom = Resample(way, slots, points);
            streams[stream * OrbStreams.StreamValues] = (short)slots;
            streams[(stream * OrbStreams.StreamValues) + 1] = (short)(1 << Label(random.Next() * total, push));
            streams[(stream * OrbStreams.StreamValues) + 2] = (short)strayFrom;
        }

        return OrbStreams.Create(streams, [.. points]);
    }

    /// <summary>The label a draw falls on, each label as likely as its push.</summary>
    private static int Label(double draw, double[] push)
    {
        for (int label = 0; label < push.Length - 1; label++)
        {
            draw -= push[label];
            if (draw < 0)
            {
                return label;
            }
        }

        return push.Length - 1;
    }

    /// <summary>
    /// Plays the flow from its start and keeps, tick by tick, the whole way of each of the first <see cref="StreamCount"/>
    /// particles born at the very centre, until each has reached the crust: in the order they were born, by particle within
    /// a tick, so short ways and long ones are kept as often as the flow has them.
    /// </summary>
    private static List<Way> Record(bool faster)
    {
        OrbFlow flow = OrbFlow.Create();
        var recording = new Way?[OrbFlow.Count];
        bool[] was = new bool[OrbFlow.Count];
        var ways = new List<Way>(StreamCount);
        int arrived = 0;
        Span<double> landed = stackalloc double[3];
        long tick = 0;
        while (arrived < StreamCount)
        {
            flow.MoveToTick(tick++, faster);
            ReadOnlySpan<float> places = flow.Places;
            int head = flow.Head;
            for (int particle = 0; particle < OrbFlow.Count; particle++)
            {
                bool alive = flow.Alive(particle);
                if (alive && !was[particle] && flow.Age(particle) == 0 && ways.Count < StreamCount)
                {
                    recording[particle] = new Way();
                    ways.Add(recording[particle]!);
                }

                if (recording[particle] is { } way)
                {
                    if (alive)
                    {
                        int at = ((particle * OrbFlow.Trail) + head) * 4;
                        way.Add(places[at], places[at + 1], places[at + 2], places[at + 3], flow.Stray(particle));
                    }
                    else
                    {
                        flow.Landed(particle, landed, out _);
                        double radius = flow.Radius(particle);
                        way.Add(landed[0] * radius, landed[1] * radius, landed[2] * radius, way.LastWidth, flow.Stray(particle));
                        recording[particle] = null;
                        arrived++;
                    }
                }

                was[particle] = alive;
            }
        }

        return ways;
    }

    /// <summary>
    /// Adds a way's points, stretched to its slots: each point at its share of the way, between the two ticks either side.
    /// </summary>
    /// <returns>The first point at which the way has broken away, or <see cref="OrbStreams.Never"/>.</returns>
    private static int Resample(Way way, int slots, List<short> points)
    {
        int last = slots * OrbStreams.PointsPerSlot;
        int ticks = way.Places.Count - 1;
        int strayFrom = OrbStreams.Never;
        for (int point = 0; point <= last; point++)
        {
            double tick = (double)point * ticks / last;
            int before = Math.Min((int)tick, ticks - 1);
            double share = tick - before;
            Place from = way.Places[before];
            Place to = way.Places[before + 1];
            points.Add(Stored(from.X + ((to.X - from.X) * share), OrbStreams.PlaceStep));
            points.Add(Stored(from.Y + ((to.Y - from.Y) * share), OrbStreams.PlaceStep));
            points.Add(Stored(from.Z + ((to.Z - from.Z) * share), OrbStreams.PlaceStep));
            points.Add(Stored(from.Width + ((to.Width - from.Width) * share), OrbStreams.WidthStep));
            if (strayFrom == OrbStreams.Never && way.Places[(int)Math.Round(tick)].Stray)
            {
                strayFrom = point;
            }
        }

        return strayFrom;
    }

    private static short Stored(double value, double step) => (short)Math.Clamp(Math.Round(value / step), short.MinValue, short.MaxValue);

    /// <summary>A recorded place of a particle's way, at one tick.</summary>
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    private readonly record struct Place(double X, double Y, double Z, double Width, bool Stray);

    /// <summary>One particle's way out, a place a tick, from its birth to the crust.</summary>
    private sealed class Way
    {
        internal List<Place> Places { get; } = [];

        internal double LastWidth => Places[^1].Width;

        internal void Add(double x, double y, double z, double width, bool stray) => Places.Add(new Place(x, y, z, width, stray));
    }
}
