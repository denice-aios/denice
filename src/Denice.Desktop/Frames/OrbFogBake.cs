// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Frames;

/// <summary>
/// Bakes the fog's lanes (<see cref="OrbFogLanes"/>) ahead of time from the decided flow (<see cref="OrbFlow"/>), so the
/// app only plays them. The flow runs from its seed until it is well under way, to a ring of frames in which as many
/// particles set out as on average (so the ring holds as many particles as the flow does); every particle that sets out
/// during that ring becomes a lane, its whole trip to the crust kept knot by knot with its width and the knot where it
/// breaks away, if it does. Those are the particles that set out in a ring of the flow, so a ring of lanes is as many
/// particles as the flow holds, gathered into its streams as they were, born as irregularly as the core pushed them out.
/// The core's push at each ring frame is how many lanes set out around then, smoothed as the flow smooths its push and
/// taken round the ring, so it repeats with the ring.
/// </summary>
internal static class OrbFogBake
{
    // The rings the ring is chosen from, well after the flow's start, and the rings the flow's average births are taken over.
    private const int FirstRing = 20 * OrbOpening.FramesPerSecond / OrbFogLanes.RingFrames;
    private const int RingsChosenFrom = 40;
    private const int AverageOver = 240 * OrbOpening.FramesPerSecond / OrbFogLanes.RingFrames;

    /// <summary>
    /// Bakes the fog's one set of lanes, from the base design's flow (each particle's sudden changes at most 3 a second):
    /// both modes play it, the faster mode faster (<see cref="OrbFog"/>).
    /// </summary>
    /// <returns>The lanes.</returns>
    internal static OrbFogLanes Bake()
    {
        long from = RingStart();
        OrbFlow flow = OrbFlow.Create();
        flow.MoveToTick(from - 1, faster: false);
        var open = new Lane?[OrbFlow.Count];
        var lanes = new List<Lane>();
        Span<double> landed = stackalloc double[3];
        int recording = 0;
        for (long tick = from; tick < from + OrbFogLanes.RingFrames || recording > 0; tick++)
        {
            flow.MoveToTick(tick, faster: false);
            ReadOnlySpan<float> places = flow.Places;
            for (int particle = 0; particle < OrbFlow.Count; particle++)
            {
                if (flow.Alive(particle))
                {
                    if (flow.Age(particle) == 0 && tick < from + OrbFogLanes.RingFrames)
                    {
                        open[particle] = new Lane((int)(tick - from));
                        recording++;
                    }

                    open[particle]?.Keep(tick - from, places.Slice(((particle * OrbFlow.Trail) + flow.Head) * OrbFogLanes.Channels, OrbFogLanes.Channels), flow.Stray(particle));
                }
                else if (open[particle] is { } lane && flow.Landed(particle, landed, out long at) && at == tick)
                {
                    lane.Land(landed, flow.Radius(particle));
                    lanes.Add(lane);
                    open[particle] = null;
                    recording--;
                }
            }
        }

        return OrbFogLanes.Of([.. lanes.Select(lane => lane.Knots)], [.. lanes.Select(lane => lane.Birth)], [.. lanes.Select(lane => lane.Stray)], Push(lanes));
    }

    /// <summary>
    /// The start of the ring, among the first well after the flow's start, whose births are nearest the flow's own average
    /// over a long run.
    /// </summary>
    private static long RingStart()
    {
        int[] births = OrbFlow.Create().BirthsPerRing((long)FirstRing * OrbFogLanes.RingFrames, OrbFogLanes.RingFrames, AverageOver);
        double average = births.Average();
        int nearest = Enumerable.Range(0, RingsChosenFrom).MinBy(ring => Math.Abs(births[ring] - average));
        return (long)(FirstRing + nearest) * OrbFogLanes.RingFrames;
    }

    /// <summary>
    /// The core's push at each ring frame: the lanes setting out, smoothed over the flow's <c>DriveSeconds</c> as the flow
    /// smooths its push, taken twice round the ring so it joins itself, and scaled to 1 on average.
    /// </summary>
    private static float[] Push(List<Lane> lanes)
    {
        var births = new double[OrbFogLanes.RingFrames];
        foreach (Lane lane in lanes)
        {
            births[lane.Birth]++;
        }

        double ease = 1 - Math.Exp(-OrbFlow.TickSeconds / OrbFlow.DriveSeconds);
        double mean = births.Average();
        double push = mean;
        var smoothed = new float[OrbFogLanes.RingFrames];
        for (int frame = 0; frame < 2 * OrbFogLanes.RingFrames; frame++)
        {
            push += (births[frame % OrbFogLanes.RingFrames] - push) * ease;
            smoothed[frame % OrbFogLanes.RingFrames] = (float)(push / mean);
        }

        return smoothed;
    }

    /// <summary>One particle's trip as it is recorded: its birth frame in the ring, its knots and where it first strays.</summary>
    private sealed class Lane(int birth)
    {
        private readonly List<double> _knots = [];

        internal int Birth { get; } = birth;

        internal int Stray { get; private set; } = -1;

        internal double[] Knots => [.. _knots];

        /// <summary>Keeps the particle's place and width at a frame of its trip, when the frame falls on a knot.</summary>
        internal void Keep(long frame, ReadOnlySpan<float> place, bool stray)
        {
            if ((frame - Birth) % OrbFogLanes.KnotFrames != 0)
            {
                return;
            }

            if (stray && Stray < 0)
            {
                Stray = _knots.Count / OrbFogLanes.Channels;
            }

            foreach (float value in place)
            {
                _knots.Add(value);
            }
        }

        /// <summary>The last knot: where the crust takes it in, as wide as it was.</summary>
        internal void Land(ReadOnlySpan<double> direction, double radius)
        {
            double width = _knots[^1];
            _knots.Add(direction[0] * radius);
            _knots.Add(direction[1] * radius);
            _knots.Add(direction[2] * radius);
            _knots.Add(width);
        }
    }
}
