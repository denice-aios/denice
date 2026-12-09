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
/// way (Tim: "Yes, the 192 and 64 is much better.  Shell of 100, yes that's okay."). A route is stored as its weights over
/// the rig's shared motions (<see cref="OrbBasis"/>): its keyframes' smooth path is calculated, and its bow, one shape over
/// the step for every primary, is carried by one shared motion. The fog is baked by <see cref="OrbFogBake"/>. The boot
/// clips' looks, jitter draws
/// and tumbles are sampled from the approved boot show (<see cref="BootShow.LookAt"/>) at 60 Hz. The embedded file is this
/// bake's output; a test holds the two together.
/// </summary>
internal static class OrbMotionBake
{
    /// <summary>The idle ring's keyframes.</summary>
    internal const int IdleKeys = 10;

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
    private const int RingFrames = IdleKeys * OrbGraph.KeyFrames;
    private const int JitterFrames = 24;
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

    // The shared motions every rig route's wander is made from: the bake's bows are one shape (half a sine) over the step,
    // so one carries them.
    private const int RouteMotions = 1;

    // The core rig's primaries: fibonacci shells through the core and out to where the mark reaches (count, radius).
    private static readonly (int Count, double Radius)[] CoreShells = [(32, 4), (64, 8.5), (96, 13)];

    // The shell rig's primaries: fibonacci shells through the sphere and on the crust (count, radius).
    private static readonly (int Count, double Radius)[] ShellShells = [(8, 8), (20, 17), (36, 25.5)];

    /// <summary>Bakes the stored motion.</summary>
    /// <returns>The motion.</returns>
    internal static OrbMotion Bake()
    {
        Chain chain = Chain.Build();
        OrbGraph graph = OrbGraph.Create(chain.Frames.Length, chain.Edges);
        OrbRig core = BakeRig(graph, chain, Shells(CoreShells), CoreSeed, CoreRoutes, CoreEnvelope);
        OrbRig shell = BakeRig(graph, chain, Shells(ShellShells), ShellSeed, ShellRoutes, ShellEnvelope);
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

    private static OrbRig BakeRig(OrbGraph graph, Chain chain, float[] primaryRest, uint seed, int routes, Func<int, bool, double> envelope)
    {
        int pose = primaryRest.Length;
        double[][] poses = Keyframes(chain, pose, seed, envelope);
        double[][] tangents = Tangents(chain, poses);
        float[] keyPose = Flatten(poses);
        float[] keyTangent = Flatten(tangents);
        var random = new SeededRandom(RouteSeed + seed);
        var wanders = new float[graph.Edges.Length * routes * pose * OrbRig.Samples];
        int at = 0;
        foreach (OrbEdge edge in graph.Edges)
        {
            double floor = RouteFloor * Math.Max(envelope(chain.Frames[edge.From], chain.InRing[edge.From]), envelope(chain.Frames[edge.To], chain.InRing[edge.To]));
            var keys = new Keys(poses[edge.From], tangents[edge.From], poses[edge.To], tangents[edge.To]);
            var stored = new Keys(keyPose.AsSpan(edge.From * pose, pose), keyTangent.AsSpan(edge.From * pose, pose), keyPose.AsSpan(edge.To * pose, pose), keyTangent.AsSpan(edge.To * pose, pose));
            for (int route = 0; route < routes; route++)
            {
                at = AddRoute(random, keys, stored, floor, wanders, at);
            }
        }

        OrbBasis basis = OrbBasis.Fit(wanders, OrbRig.Samples, RouteMotions);
        return OrbRig.Create(graph, primaryRest, keyPose, keyTangent, routes, basis, Weigh(basis, wanders, pose));
    }

    /// <summary>
    /// Every route's weights from its wanders (each coordinate's wander over the route's samples): per route, per shared
    /// motion, the coordinates.
    /// </summary>
    private static float[] Weigh(OrbBasis basis, float[] wanders, int pose)
    {
        int length = basis.Length;
        int count = basis.Count;
        int routes = wanders.Length / (pose * length);
        var weights = new float[routes * count * pose];
        Span<float> weight = stackalloc float[count];
        for (int route = 0; route < routes; route++)
        {
            for (int coordinate = 0; coordinate < pose; coordinate++)
            {
                basis.Weigh(wanders.AsSpan(((route * pose) + coordinate) * length, length), weight);
                for (int curve = 0; curve < count; curve++)
                {
                    weights[(((route * count) + curve) * pose) + coordinate] = weight[curve];
                }
            }
        }

        return weights;
    }

    /// <summary>
    /// Every keyframe's pose: each primary's slow field, two sines over the idle ring's length with their own reach and
    /// phase for each axis, at the keyframe's frame, times the rig's reach there.
    /// </summary>
    private static double[][] Keyframes(Chain chain, int pose, uint seed, Func<int, bool, double> envelope)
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
            double angle = 2 * Math.PI * (frame % RingFrames) / RingFrames;
            double scale = envelope(frame, chain.InRing[key]);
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
    /// One route: the smooth path between its keyframes, sampled <see cref="OrbRig.Samples"/> times, each primary bowed away
    /// from it sideways to its step by a random reach and direction. What is kept is each coordinate's wander over the
    /// samples: the bowed sample less the smooth path through the keyframes as they are stored.
    /// </summary>
    private static int AddRoute(SeededRandom random, in Keys keys, in Keys stored, double floor, float[] wanders, int at)
    {
        int pose = keys.From.Length;
        Span<double> bow = stackalloc double[3];
        Span<double> step = stackalloc double[3];
        for (int point = 0; point < pose; point += 3)
        {
            for (int axis = 0; axis < 3; axis++)
            {
                step[axis] = keys.To[point + axis] - keys.From[point + axis];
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
            for (int sample = 0; sample < OrbRig.Samples; sample++)
            {
                double s = OrbRig.SampleShare(sample);
                double sideways = reach * Math.Sin(Math.PI * s);
                for (int axis = 0; axis < 3; axis++)
                {
                    int i = point + axis;
                    float bowed = (float)(keys.Path(s, i) + (bow[axis] * sideways));
                    wanders[at + (i * OrbRig.Samples) + sample] = (float)(bowed - stored.Path(s, i));
                }
            }
        }

        return at + (OrbRig.Samples * pose);
    }

    /// <summary>The boot clips' looks, and each jitter variation's draws and tumble, at 60 Hz.</summary>
    private static OrbOpening Opening()
    {
        double jitterSeconds = BootShow.End - BootShow.JitterFrom;
        var looks = new float[OrbOpening.BootClips][];
        looks[(int)OrbClip.LeadIn] = Looks(BootShow.LookAt, BootShow.JitterFrom - (1.0 / OrbOpening.FramesPerSecond));
        looks[(int)OrbClip.Loop] = Looks(_ => BootShow.HoldLook, 0);
        looks[(int)OrbClip.JitterToStart] = Looks(t => BootShow.LookAt(BootShow.JitterFrom + t), jitterSeconds);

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

        return OrbOpening.Create(looks, jitter, spin, shakes);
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

    private static float[] Flatten(double[][] rows) => rows.SelectMany(row => row.Select(value => (float)value)).ToArray();

    /// <summary>Two keyframes' poses and tangents, and the smooth path between them.</summary>
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    private readonly ref struct Keys(ReadOnlySpan<double> from, ReadOnlySpan<double> fromTangent, ReadOnlySpan<double> to, ReadOnlySpan<double> toTangent)
    {
        internal Keys(ReadOnlySpan<float> from, ReadOnlySpan<float> fromTangent, ReadOnlySpan<float> to, ReadOnlySpan<float> toTangent)
            : this(Widen(from), Widen(fromTangent), Widen(to), Widen(toTangent))
        {
        }

        internal ReadOnlySpan<double> From { get; } = from;

        internal ReadOnlySpan<double> To { get; } = to;

        private ReadOnlySpan<double> FromTangent { get; } = fromTangent;

        private ReadOnlySpan<double> ToTangent { get; } = toTangent;

        /// <summary>The smooth path's value for one coordinate at a share of the way.</summary>
        internal double Path(double s, int i) => OrbRig.Hermite(s, From[i], FromTangent[i], To[i], ToTangent[i], OrbGraph.KeySeconds);

        private static double[] Widen(ReadOnlySpan<float> values)
        {
            var wide = new double[values.Length];
            for (int at = 0; at < values.Length; at++)
            {
                wide[at] = values[at];
            }

            return wide;
        }
    }

    /// <summary>
    /// The motion graph's keyframes and steps, 10 frames apart: the lead-in's keyframes from frame 0 to the mark, the
    /// jitter's from the mark to the show's end, and the idle ring. Each keyframe has its frame on the walk (the ring's from
    /// its own start), its neighbours for its tangent, and whether it is on the ring.
    /// </summary>
    private sealed class Chain
    {
        private Chain(int[] frames, bool[] inRing, int[] before, int[] after, OrbEdge[] edges)
        {
            Frames = frames;
            InRing = inRing;
            Before = before;
            After = after;
            Edges = edges;
        }

        internal int[] Frames { get; }

        internal bool[] InRing { get; }

        internal int[] Before { get; }

        internal int[] After { get; }

        internal OrbEdge[] Edges { get; }

        internal static Chain Build()
        {
            int mark = LeadInSteps;
            int firstRing = mark + JitterSteps;
            int keys = firstRing + IdleKeys;
            int landing = firstRing + ((JitterSteps + LeadInSteps) % IdleKeys);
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
            for (int key = 0; key < IdleKeys; key++)
            {
                int at = firstRing + key;
                frames[at] = key * OrbGraph.KeyFrames;
                inRing[at] = true;
                before[at] = firstRing + ((key + IdleKeys - 1) % IdleKeys);
                after[at] = firstRing + ((key + 1) % IdleKeys);
                edges.Add(new OrbEdge(OrbClip.Idle, at, after[at]));
            }

            return new Chain(frames, inRing, before, after, [.. edges]);
        }
    }
}
