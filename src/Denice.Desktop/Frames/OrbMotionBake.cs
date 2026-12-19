// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Frames;

/// <summary>
/// Bakes the orb's stored motion (<see cref="OrbMotion"/>) ahead of time, with fixed seeds, so the app only plays it. Tim:
/// "THis is now jsut playing not computeing any more as we do the math up front and just store it." The motion graph's
/// keyframes are 10 frames apart (Tim: "KeyFrames every 10 frames"): the lead-in's chain from the start to the mark, the
/// mark's loop back to itself, the jitter's chain from the mark into the idle ring, and the idle ring of
/// <see cref="IdleKeys"/> keyframes. Every keyframe is drawn from one slow field per control point (Tim: "more difference in
/// our key frames and more "activity" even in idle"), and every route bows away from the smooth path between its keyframes
/// at random. Both stay inside the motion rule (Tim: "WE LIMITED all motion to 3 per seciond BY DESIGN"): the field turns
/// a point around at most about twice a second, and a route bows sideways to its step, so it never sends a point back the
/// way it came. The core rig (<see cref="CorePrimaries"/> primaries, <see cref="CoreRoutes"/> routes for each step) and the
/// shell rig (<see cref="ShellPrimaries"/> primaries, <see cref="ShellRoutes"/> routes for each step) are baked the same
/// way (Tim: "Yes, the 192 and 64 is much better.  Shell of 100, yes that's okay."). The boot clips' looks, jitter draws
/// and tumbles are sampled from the approved boot show (<see cref="BootShow.LookAt"/>) at 60 Hz. The core rig's graph also
/// holds a showing's clips (<see cref="OrbShowingBeats"/>), after the idle ring: a gather chain from every shared ring
/// keyframe to the figure keyframe, the figure's hold back to itself, and the release's chain back to the ring, each going
/// on along the ring's field as its reach eases down to the mark's quiet while the figure is formed, so it reads, and back
/// up as it releases, so a showing leaves and rejoins the ring as smoothly as the ring's own steps; their looks and the
/// figure tracks (the change, the flip and the sway) are sampled from the beats at 60 Hz. The embedded file is this bake's
/// output; a test holds the two together.
/// </summary>
internal static class OrbMotionBake
{
    /// <summary>The core and fog layer's idle ring's keyframes.</summary>
    internal const int IdleKeys = 10;

    /// <summary>
    /// The shell layer's idle ring's keyframes: its own ring, a different length from the core's, so the two layers walk
    /// their own keyframes and routes and are put together only as a frame is drawn.
    /// </summary>
    internal const int ShellIdleKeys = 15;

    /// <summary>The core rig's primary control points.</summary>
    internal const int CorePrimaries = 192;

    /// <summary>The core rig's routes for each step.</summary>
    internal const int CoreRoutes = 10;

    /// <summary>The shell rig's primary control points.</summary>
    internal const int ShellPrimaries = 64;

    /// <summary>The shell rig's routes for each step.</summary>
    internal const int ShellRoutes = 100;

    /// <summary>The jitter's stored variations.</summary>
    internal const int JitterVariations = 4;

    private const int LeadInSteps = (int)(BootShow.JitterFrom * OrbOpening.FramesPerSecond) / OrbGraph.KeyFrames;
    private const int JitterSteps = (int)((BootShow.End - BootShow.JitterFrom) * OrbOpening.FramesPerSecond) / OrbGraph.KeyFrames;
    private const int JitterFrames = 24;
    private const int JitterLeaveSteps = (int)((BootShow.OpenFrom - BootShow.JitterFrom) * OrbOpening.FramesPerSecond) / OrbGraph.KeyFrames;
    private const int FigureKeys = (((IdleKeys + OrbGraph.SharedEvery - 1) / OrbGraph.SharedEvery) * (OrbShowingBeats.GatherSteps - 1)) + OrbShowingBeats.ReleaseSteps;
    private const int ShakeCount = 4096;
    private const double SecondHarmonic = 0.4;
    private const double CoreReach = 1.5;
    private const double ShellReach = 1.0;
    private const double MarkReach = 0.25;
    private const double RouteSpread = 0.5;
    private const double RouteFloor = 0.05;
    private const double StillStart = 0.5;
    private const double TumbleSettle = 1.5;
    private const uint CoreSeed = 29;
    private const uint ShellSeed = 31;
    private const uint RouteSeed = 17;
    private const uint JitterSeed = 7;

    // The core rig's primaries: fibonacci shells through the core and out to where the mark reaches (count, radius).
    private static readonly (int Count, double Radius)[] CoreShells = [(32, 4), (64, 8.5), (96, 13)];

    // The shell rig's primaries: fibonacci shells through the sphere and on the crust (count, radius).
    private static readonly (int Count, double Radius)[] ShellShells = [(8, 8), (20, 17), (36, 25.5)];

    /// <summary>Bakes the stored motion.</summary>
    /// <returns>The motion.</returns>
    internal static OrbMotion Bake()
    {
        Chain chain = Chain.Build(IdleKeys, figure: true);
        OrbGraph graph = OrbGraph.Create(chain.Frames.Length, chain.Edges);
        OrbRig core = BakeRig(graph, chain, Shells(CoreShells), CoreSeed, CoreRoutes, chain.Reaches(CoreEnvelope, CoreReach));
        Chain shellChain = Chain.Build(ShellIdleKeys, figure: false);
        OrbGraph shellGraph = OrbGraph.Create(shellChain.Frames.Length, shellChain.Edges);
        OrbRig shell = BakeRig(shellGraph, shellChain, Shells(ShellShells), ShellSeed, ShellRoutes, shellChain.Reaches(ShellEnvelope, ShellReach));
        return OrbMotion.Create(core, shell, Opening(), OrbFogBake.Bake());
    }

    /// <summary>The core's reach at a frame of the walk: still at the start, quieter while the mark is formed so it reads.</summary>
    private static double CoreEnvelope(int frame, bool ring)
    {
        double seconds = (double)frame / OrbOpening.FramesPerSecond;
        double share;
        if (ring || seconds >= BootShow.OpenFrom + (BootShow.OpenFrom - BootShow.JitterFrom))
        {
            share = 1;
        }
        else if (seconds <= BootShow.MarkFrom)
        {
            share = OrbLook.Smooth(seconds / StillStart);
        }
        else if (seconds <= BootShow.JitterFrom)
        {
            share = 1 + ((MarkReach - 1) * OrbLook.Smooth((seconds - BootShow.MarkFrom) / (BootShow.MarkFormed - BootShow.MarkFrom)));
        }
        else
        {
            share = MarkReach + ((1 - MarkReach) * OrbLook.Smooth((seconds - BootShow.JitterFrom) / (2 * (BootShow.OpenFrom - BootShow.JitterFrom))));
        }

        return share * CoreReach;
    }

    /// <summary>The shell's reach at a frame of the walk: still at the start, then the field's whole reach.</summary>
    private static double ShellEnvelope(int frame, bool ring) => (ring ? 1 : OrbLook.Smooth((double)frame / OrbOpening.FramesPerSecond / StillStart)) * ShellReach;

    private static float[] Shells((int Count, double Radius)[] shells)
    {
        var points = new List<float>();
        foreach ((int count, double radius) in shells)
        {
            for (int index = 0; index < count; index++)
            {
                double y = 1 - ((index + 0.5) / count * 2);
                double ring = Math.Sqrt(1 - (y * y));
                (double sin, double cos) = Math.SinCos(index * 2.399963);
                points.Add((float)(cos * ring * radius));
                points.Add((float)(y * radius));
                points.Add((float)(sin * ring * radius));
            }
        }

        return [.. points];
    }

    private static OrbRig BakeRig(OrbGraph graph, Chain chain, float[] primaryRest, uint seed, int routes, double[] reaches)
    {
        int pose = primaryRest.Length;
        double[][] poses = Keyframes(chain, pose, seed, reaches);
        double[][] tangents = Tangents(chain, poses);
        OrbWide keyPose = OrbWide.Of(Flatten(poses));
        OrbWide keyTangent = OrbWide.Of(Flatten(tangents));
        var random = new SeededRandom(RouteSeed + seed);
        var scales = new float[graph.Edges.Length * routes];
        var bows = new sbyte[scales.Length * pose];
        var bow = new double[pose];
        int at = 0;
        foreach (OrbEdge edge in graph.Edges)
        {
            double floor = RouteFloor * Math.Max(reaches[edge.From], reaches[edge.To]);
            for (int route = 0; route < routes; route++, at++)
            {
                Bow(random, poses[edge.From], poses[edge.To], floor, bow);
                scales[at] = OrbPacked.ScaleOf(bow, OrbPacked.Narrow);
                OrbPacked.ToNarrow(bow, scales[at], bows.AsSpan(at * pose, pose));
            }
        }

        return OrbRig.Create(graph, primaryRest, keyPose, keyTangent, routes, scales, bows);
    }

    /// <summary>
    /// Every keyframe's pose: each primary's slow field, two sines over the idle ring's length with their own reach and
    /// phase for each axis, at the keyframe's frame, times the rig's reach there.
    /// </summary>
    private static double[][] Keyframes(Chain chain, int pose, uint seed, double[] reaches)
    {
        var random = new SeededRandom(seed);
        var reach = new double[pose * 2];
        var phase = new double[pose * 2];
        for (int at = 0; at < reach.Length; at++)
        {
            reach[at] = (0.5 + (0.5 * random.Next())) * (at % 2 == 0 ? 1 : SecondHarmonic);
            phase[at] = random.Next() * Math.PI * 2;
        }

        var poses = new double[chain.Frames.Length][];
        for (int key = 0; key < poses.Length; key++)
        {
            int frame = chain.Frames[key];
            double angle = 2 * Math.PI * (frame % chain.RingFrames) / chain.RingFrames;
            double scale = reaches[key];
            poses[key] = new double[pose];
            for (int at = 0; at < pose; at++)
            {
                poses[key][at] = scale * ((reach[at * 2] * Math.Sin(angle + phase[at * 2])) + (reach[(at * 2) + 1] * Math.Sin((2 * angle) + phase[(at * 2) + 1])));
            }
        }

        return poses;
    }

    /// <summary>Each keyframe's one tangent: still at the start, otherwise from the keyframe before to the one after (Catmull-Rom).</summary>
    private static double[][] Tangents(Chain chain, double[][] poses)
    {
        var tangents = new double[poses.Length][];
        for (int key = 0; key < poses.Length; key++)
        {
            int before = chain.Before[key];
            int after = chain.After[key];
            tangents[key] = before < 0
                ? new double[poses[key].Length]
                : poses[after].Select((value, at) => (value - poses[before][at]) / (2 * OrbGraph.KeySeconds)).ToArray();
        }

        return tangents;
    }

    /// <summary>
    /// One route's bows: each primary bowed away from the smooth path between its keyframes, sideways to its step, by a
    /// random reach and direction.
    /// </summary>
    private static void Bow(SeededRandom random, double[] from, double[] to, double floor, double[] bows)
    {
        int pose = from.Length;
        Span<double> bow = stackalloc double[3];
        Span<double> step = stackalloc double[3];
        for (int point = 0; point < pose; point += 3)
        {
            for (int axis = 0; axis < 3; axis++)
            {
                step[axis] = to[point + axis] - from[point + axis];
                bow[axis] = random.NextCentered();
            }

            double travel = Math.Sqrt((step[0] * step[0]) + (step[1] * step[1]) + (step[2] * step[2]));
            if (travel > 1e-9)
            {
                double along = ((bow[0] * step[0]) + (bow[1] * step[1]) + (bow[2] * step[2])) / (travel * travel);
                for (int axis = 0; axis < 3; axis++)
                {
                    bow[axis] -= along * step[axis];
                }
            }

            double length = Math.Sqrt((bow[0] * bow[0]) + (bow[1] * bow[1]) + (bow[2] * bow[2]));
            double reach = ((RouteSpread * travel) + floor) * (0.5 + (0.5 * random.Next())) / Math.Max(length, 1e-9);
            for (int axis = 0; axis < 3; axis++)
            {
                bows[point + axis] = bow[axis] * reach;
            }
        }
    }

    /// <summary>
    /// Every clip's looks, each jitter variation's draws and tumble, and a showing's figure tracks (the change, the flip and
    /// one sway), at 60 Hz.
    /// </summary>
    private static OrbOpening Opening()
    {
        double jitterSeconds = BootShow.End - BootShow.JitterFrom;
        var looks = new float[OrbOpening.Clips][];
        looks[(int)OrbClip.LeadIn] = Looks(BootShow.LookAt, BootShow.JitterFrom - (1.0 / OrbOpening.FramesPerSecond));
        looks[(int)OrbClip.Loop] = Looks(_ => BootShow.HoldLook, 0);
        looks[(int)OrbClip.JitterToStart] = Looks(t => BootShow.LookAt(BootShow.JitterFrom + t), jitterSeconds);
        looks[(int)OrbClip.Idle] = Looks(_ => OrbLook.Idle, 0);
        looks[(int)OrbClip.Gather] = Looks(OrbShowingBeats.GatherLook, OrbShowingBeats.GatherSeconds);
        looks[(int)OrbClip.Hold] = Looks(_ => OrbShowingBeats.HeldLook, 0);
        looks[(int)OrbClip.Release] = Looks(OrbShowingBeats.ReleaseLook, OrbShowingBeats.ReleaseSeconds);
        looks[(int)OrbClip.JitterToFigure] = Looks(OrbShowingBeats.JitterToFigureLook, OrbShowingBeats.GatherSeconds);
        float[][] figure =
        [
            Track(OrbShowingBeats.ChangeAt, OrbShowingBeats.ChangeSeconds),
            Track(OrbShowingBeats.FlipAt, OrbShowingBeats.FlipSeconds),
            Track(OrbShowingBeats.SwayAt, OrbShowingBeats.SwaySeconds - (1.0 / OrbOpening.FramesPerSecond)),
        ];

        var random = new SeededRandom(JitterSeed);
        var shakes = new float[ShakeCount];
        for (int at = 0; at < shakes.Length; at++)
        {
            shakes[at] = (float)random.NextCentered();
        }

        var jitter = new float[JitterVariations][];
        var spin = new float[JitterVariations][];
        for (int variation = 0; variation < JitterVariations; variation++)
        {
            jitter[variation] = new float[JitterFrames * OrbOpening.JitterChannels];
            for (int at = 0; at < jitter[variation].Length; at += OrbOpening.JitterChannels)
            {
                jitter[variation][at] = (float)random.Next();
                for (int channel = 1; channel < OrbOpening.JitterChannels; channel++)
                {
                    jitter[variation][at + channel] = (float)random.NextCentered();
                }
            }

            spin[variation] = Tumble(variation * 0.37, jitterSeconds);
        }

        return OrbOpening.Create(looks, jitter, spin, shakes, figure);
    }

    /// <summary>One channel sampled at every 60 Hz frame from 0 to the time, both ends kept.</summary>
    private static float[] Track(Func<double, double> channel, double seconds)
    {
        int frames = (int)Math.Round(seconds * OrbOpening.FramesPerSecond) + 1;
        var track = new float[frames];
        for (int frame = 0; frame < frames; frame++)
        {
            track[frame] = (float)channel((double)frame / OrbOpening.FramesPerSecond);
        }

        return track;
    }

    private static float[] Looks(Func<double, OrbLook> look, double seconds)
    {
        int frames = (int)Math.Round(seconds * OrbOpening.FramesPerSecond) + 1;
        var track = new float[frames * OrbOpening.LookChannels];
        for (int frame = 0; frame < frames; frame++)
        {
            OrbLook at = look((double)frame / OrbOpening.FramesPerSecond);
            int index = frame * OrbOpening.LookChannels;
            track[index] = (float)at.Radius;
            track[index + 1] = (float)at.Density;
            track[index + 2] = (float)at.Filaments;
            track[index + 3] = (float)at.Core;
            track[index + 4] = (float)at.Morph;
            track[index + 5] = (float)at.Jitter;
            track[index + 6] = (float)at.Fade;
        }

        return track;
    }

    /// <summary>
    /// The tumble the jitter starts (JARVIS's transition: energy 1, x .985 a frame), its phase moved by the variation,
    /// settled to rest over the clip's last second so the clip ends on its keyframe.
    /// </summary>
    private static float[] Tumble(double phase, double seconds)
    {
        int frames = (int)Math.Round(seconds * OrbOpening.FramesPerSecond) + 1;
        var track = new float[frames * OrbOpening.SpinChannels];
        double energy = 1;
        double x = 0;
        double y = 0;
        double z = 0;
        for (int frame = 1; frame < frames; frame++)
        {
            double t = phase + BootShow.JitterFrom + ((double)frame / OrbOpening.FramesPerSecond);
            double settle = 1 - OrbLook.Smooth((((double)frame / OrbOpening.FramesPerSecond) - TumbleSettle) / (seconds - TumbleSettle));
            energy *= 0.985;
            if (energy > 0.05)
            {
                x += energy * settle * 0.012 * Math.Sin(t * 1.7);
                y += energy * settle * 0.015;
                z += energy * settle * 0.008 * Math.Cos(t * 1.3);
            }

            track[frame * 3] = (float)x;
            track[(frame * 3) + 1] = (float)y;
            track[(frame * 3) + 2] = (float)z;
        }

        return track;
    }

    private static double[] Flatten(double[][] rows) => [.. rows.SelectMany(row => row)];

    /// <summary>
    /// The motion graph's keyframes and steps, 10 frames apart: the lead-in's keyframes from frame 0 to the mark, the
    /// jitter's from the mark to the show's end, the idle ring, and, for the core, a showing's: a gather chain from every
    /// shared ring keyframe into the figure keyframe, and the release's chain from it back to the ring's first keyframe.
    /// Each keyframe has its frame on the walk (the ring's from its own start, a showing's on the ring's field), its
    /// neighbours for its tangent, whether it is on the ring, and, for a showing's, its share of the rig's reach.
    /// </summary>
    private sealed class Chain
    {
        private Chain(int[] frames, bool[] inRing, int[] before, int[] after, OrbEdge[] edges, int ringFrames, double[] shares)
        {
            RingFrames = ringFrames;
            Frames = frames;
            InRing = inRing;
            Before = before;
            After = after;
            Edges = edges;
            Shares = shares;
        }

        internal int[] Frames { get; }

        internal int RingFrames { get; }

        internal bool[] InRing { get; }

        internal int[] Before { get; }

        internal int[] After { get; }

        internal OrbEdge[] Edges { get; }

        // Each showing keyframe's share of the rig's whole reach; NaN for the walk's own, whose reach is its envelope's.
        internal double[] Shares { get; }

        internal static Chain Build(int idleKeys, bool figure)
        {
            int mark = LeadInSteps;
            int firstRing = mark + JitterSteps;
            int keys = firstRing + idleKeys + (figure ? FigureKeys : 0);
            int landing = firstRing + ((JitterSteps + LeadInSteps) % idleKeys);
            var frames = new int[keys];
            var inRing = new bool[keys];
            var before = new int[keys];
            var after = new int[keys];
            var edges = new List<OrbEdge>();
            for (int key = 0; key < firstRing; key++)
            {
                frames[key] = key * OrbGraph.KeyFrames;
                before[key] = key - 1;
                after[key] = key + 1 == firstRing ? landing : key + 1;
                edges.Add(new OrbEdge(key < mark ? OrbClip.LeadIn : OrbClip.JitterToStart, key, after[key]));
            }

            edges.Insert(mark, new OrbEdge(OrbClip.Loop, mark, mark));
            for (int key = 0; key < idleKeys; key++)
            {
                int at = firstRing + key;
                frames[at] = key * OrbGraph.KeyFrames;
                inRing[at] = true;
                before[at] = firstRing + ((key + idleKeys - 1) % idleKeys);
                after[at] = firstRing + ((key + 1) % idleKeys);
                edges.Add(new OrbEdge(OrbClip.Idle, at, after[at]));
            }

            var shares = new double[keys];
            Array.Fill(shares, double.NaN);
            if (figure)
            {
                AddFigure(firstRing, idleKeys, frames, before, after, shares, edges);
            }

            return new Chain(frames, inRing, before, after, [.. edges], idleKeys * OrbGraph.KeyFrames, shares);
        }

        /// <summary>Each keyframe's reach: the walk's own from its envelope, a showing's its share of the whole reach.</summary>
        internal double[] Reaches(Func<int, bool, double> envelope, double whole) =>
            [.. Enumerable.Range(0, Frames.Length).Select(key => double.IsNaN(Shares[key]) ? envelope(Frames[key], InRing[key]) : Shares[key] * whole)];

        /// <summary>
        /// A showing's keyframes and steps after the ring. The gather leaves each shared ring keyframe (every other one, from
        /// the ring's first) on its own chain, which goes on along the ring's field as its reach eases down, so it leaves the
        /// ring as smoothly as the ring's own steps; every chain ends on the one figure keyframe, at the mark's quiet reach,
        /// whose hold returns to itself. The release's one chain goes on along the field from the figure keyframe, its reach
        /// easing back up, onto the ring's first keyframe. The figure keyframe sits on the field where the release begins.
        /// </summary>
        private static void AddFigure(int firstRing, int idleKeys, int[] frames, int[] before, int[] after, double[] shares, List<OrbEdge> edges)
        {
            int inner = OrbShowingBeats.GatherSteps - 1;
            int entries = (idleKeys + OrbGraph.SharedEvery - 1) / OrbGraph.SharedEvery;
            int formed = firstRing + idleKeys + (entries * inner);
            int release = formed + 1;
            int Ring(int offset) => (((offset % idleKeys) + idleKeys) % idleKeys) * OrbGraph.KeyFrames;
            double Gathered(int step) => 1 + ((MarkReach - 1) * OrbLook.Smooth((double)step / OrbShowingBeats.GatherSteps));
            double Released(int step) => 1 + ((MarkReach - 1) * (1 - OrbLook.Smooth((double)step / OrbShowingBeats.ReleaseSteps)));

            frames[formed] = Ring(-OrbShowingBeats.ReleaseSteps);
            shares[formed] = MarkReach;
            after[formed] = release;
            for (int entry = 0; entry < entries; entry++)
            {
                int ring = entry * OrbGraph.SharedEvery;
                int first = firstRing + idleKeys + (entry * inner);
                for (int step = 1; step <= inner; step++)
                {
                    int key = first + step - 1;
                    frames[key] = Ring(ring + step);
                    shares[key] = Gathered(step);
                    before[key] = step == 1 ? firstRing + ring : key - 1;
                    after[key] = step == inner ? formed : key + 1;
                    edges.Add(new OrbEdge(OrbClip.Gather, before[key], key));
                }

                edges.Add(new OrbEdge(OrbClip.Gather, first + inner - 1, formed));
                if (frames[first + inner - 1] == Ring(-OrbShowingBeats.ReleaseSteps - 1))
                {
                    before[formed] = first + inner - 1;
                }
            }

            edges.Add(new OrbEdge(OrbClip.Hold, formed, formed));
            for (int step = 1; step < OrbShowingBeats.ReleaseSteps; step++)
            {
                int key = release + step - 1;
                frames[key] = Ring(step - OrbShowingBeats.ReleaseSteps);
                shares[key] = Released(step);
                before[key] = key - 1;
                after[key] = step == OrbShowingBeats.ReleaseSteps - 1 ? firstRing : key + 1;
                edges.Add(new OrbEdge(OrbClip.Release, before[key], key));
            }

            edges.Add(new OrbEdge(OrbClip.Release, release + OrbShowingBeats.ReleaseSteps - 2, firstRing));

            // The boot show's jitter into a figure: from the jitter's keyframe as the mark has left, one step onto the gather
            // chain that goes on along the ring's field from there, so no new keyframe is stored.
            int left = LeadInSteps + JitterLeaveSteps;
            int along = (frames[left] / OrbGraph.KeyFrames) % idleKeys;
            int joined = along / OrbGraph.SharedEvery;
            edges.Add(new OrbEdge(OrbClip.JitterToFigure, left, firstRing + idleKeys + (joined * inner)));
        }
    }
}
