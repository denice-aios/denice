// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Frames;

/// <summary>
/// One of the orb's two rigs, baked ahead of time (<see cref="OrbMotionBake"/>): the core rig, which the core's points and
/// the mark follow, or the shell rig, which the sphere and the crust follow (Tim: "BUT THE key is they are different only
/// the modifies get applied the same"). A rig has primary control points, stored, and secondary ones calculated from them:
/// each primary gives <see cref="SecondariesPerPrimary"/>, a third of the way toward each of its nearest primaries, moved
/// by the same share of the two. Each keyframe of the motion graph (<see cref="OrbGraph"/>) poses the primaries and gives
/// each one tangent; each edge has the rig's own stored routes. A route is the smooth path between its keyframes (leaving
/// and reaching each along that keyframe's one tangent) bowed sideways: each primary's one stored control point, its bow,
/// is how far the route leaves the smooth path, most at the middle of the step and none at its keyframes. The route is
/// played as a smooth curve through its keyframes and <see cref="Samples"/> points of it, so every route through a
/// keyframe joins the next one smoothly. The keyframes are stored as 16-bit steps and each route's bows as 8-bit steps of
/// the route's own largest bow (<see cref="OrbPacked"/>). Displacements are in the orb's units from each control point's
/// rest; tangents are per second.
/// </summary>
internal sealed class OrbRig
{
    /// <summary>The points of each route the route is played through between its keyframes.</summary>
    internal const int Samples = 5;

    /// <summary>The secondary control points calculated from each primary one.</summary>
    internal const int SecondariesPerPrimary = 2;

    private const int Segments = Samples + 1;
    private const double SegmentSeconds = OrbGraph.KeySeconds / Segments;

    // Each point of a route: the smooth path's four weights (from, its tangent, to, its tangent) and the bow's share there.
    private static readonly double[][] SampleWeights = [.. Enumerable.Range(0, Segments + 1).Select(index => Weights((double)index / Segments))];

    private readonly OrbGraph _graph;
    private readonly float[] _primaryRest;
    private readonly float[] _controlRest;
    private readonly int[] _secondaryOf;
    private readonly OrbWide _keyPose;
    private readonly OrbWide _keyTangent;
    private readonly float[] _bowScales;
    private readonly sbyte[] _bows;

    private OrbRig(OrbGraph graph, float[] primaryRest, OrbWide keyPose, OrbWide keyTangent, int routes, float[] bowScales, sbyte[] bows)
    {
        _graph = graph;
        _primaryRest = primaryRest;
        _keyPose = keyPose;
        _keyTangent = keyTangent;
        Routes = routes;
        _bowScales = bowScales;
        _bows = bows;
        _secondaryOf = Secondaries(primaryRest);
        _controlRest = new float[primaryRest.Length * (1 + SecondariesPerPrimary)];
        primaryRest.CopyTo(_controlRest, 0);
        Second<float>(_controlRest, primaryRest.Length);
    }

    /// <summary>Gets the motion graph the rig's routes follow.</summary>
    internal OrbGraph Graph => _graph;

    /// <summary>Gets the routes stored for each edge.</summary>
    internal int Routes { get; }

    /// <summary>Gets the primary control points.</summary>
    internal int PrimaryCount => _primaryRest.Length / 3;

    /// <summary>Gets the primary control points' rest positions: x, y and z for each, in the orb's units.</summary>
    internal ReadOnlySpan<float> PrimaryRest => _primaryRest;

    /// <summary>Gets every control point's rest position, primaries then secondaries: x, y and z for each.</summary>
    internal ReadOnlySpan<float> ControlRest => _controlRest;

    /// <summary>Gets each keyframe's stored pose: the primaries' displacements, x, y and z for each.</summary>
    internal OrbWide StoredPoses => _keyPose;

    /// <summary>Gets each keyframe's stored tangent: the primaries' velocities, per second.</summary>
    internal OrbWide StoredTangents => _keyTangent;

    /// <summary>Gets each keyframe's pose: the primaries' displacements, x, y and z for each.</summary>
    internal ReadOnlySpan<float> KeyPoses => _keyPose.Values;

    /// <summary>Gets each keyframe's tangent: the primaries' velocities, per second.</summary>
    internal ReadOnlySpan<float> KeyTangents => _keyTangent.Values;

    /// <summary>Gets each route's bow step: per edge, per route, one size of the route's 8-bit steps.</summary>
    internal ReadOnlySpan<float> BowScales => _bowScales;

    /// <summary>Gets every route's bows: per edge, per route, each primary's x, y and z, in steps of the route's size.</summary>
    internal ReadOnlySpan<sbyte> Bows => _bows;

    /// <summary>Creates a rig from its stored parts, checking that they line up.</summary>
    /// <param name="graph">The motion graph.</param>
    /// <param name="primaryRest">The primaries' rest positions.</param>
    /// <param name="keyPose">The keyframes' poses.</param>
    /// <param name="keyTangent">The keyframes' tangents.</param>
    /// <param name="routes">The routes stored for each edge.</param>
    /// <param name="bowScales">Each route's bow step.</param>
    /// <param name="bows">Every route's bows.</param>
    /// <returns>The rig.</returns>
    /// <exception cref="InvalidDataException">The parts do not line up.</exception>
    internal static OrbRig Create(OrbGraph graph, float[] primaryRest, OrbWide keyPose, OrbWide keyTangent, int routes, float[] bowScales, sbyte[] bows)
    {
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentNullException.ThrowIfNull(primaryRest);
        ArgumentNullException.ThrowIfNull(keyPose);
        ArgumentNullException.ThrowIfNull(keyTangent);
        ArgumentNullException.ThrowIfNull(bowScales);
        ArgumentNullException.ThrowIfNull(bows);
        int pose = primaryRest.Length;
        bool lined = pose / 3 > SecondariesPerPrimary && pose % 3 == 0 && keyPose.Length == graph.KeyCount * pose && keyTangent.Length == keyPose.Length
            && routes > 0 && bowScales.Length == (long)graph.Edges.Length * routes && bows.Length == (long)bowScales.Length * pose;
        if (!lined)
        {
            throw new InvalidDataException("The orb's rig does not line up: its keyframes, edges and routes disagree.");
        }

        return new OrbRig(graph, primaryRest, keyPose, keyTangent, routes, bowScales, bows);
    }

    /// <summary>
    /// The smooth path's weights at a share of the step (cubic Hermite, its tangents per second) and the bow's share there:
    /// none at the keyframes, all of it at the middle.
    /// </summary>
    /// <param name="s">The share of the step, 0..1.</param>
    /// <returns>The weights of the start, its tangent, the end and its tangent, then the bow's share.</returns>
    internal static double[] Weights(double s)
    {
        double s2 = s * s;
        double s3 = s2 * s;
        return [(2 * s3) - (3 * s2) + 1, (s3 - (2 * s2) + s) * OrbGraph.KeySeconds, (-2 * s3) + (3 * s2), (s3 - s2) * OrbGraph.KeySeconds, Math.Sin(Math.PI * s)];
    }

    /// <summary>
    /// Evaluates one route of an edge: every control point's displacement, primaries then secondaries, at a time of the step.
    /// </summary>
    /// <param name="edge">The edge.</param>
    /// <param name="route">The edge's route.</param>
    /// <param name="seconds">The time into the step, clamped to its length.</param>
    /// <param name="displacement">Every control point's displacement, x, y and z for each.</param>
    internal void Evaluate(int edge, int route, double seconds, Span<double> displacement)
    {
        int pose = _primaryRest.Length;
        OrbEdge played = _graph.Edges[edge];
        var step = new Step(_keyPose.Values, _keyTangent.Values, _bows, played.From * pose, played.To * pose, ((edge * Routes) + route) * pose, _bowScales[(edge * Routes) + route]);
        double t = Math.Clamp(seconds / OrbGraph.KeySeconds, 0, 1) * Segments;
        int segment = Math.Min((int)t, Segments - 1);
        double s = t - segment;
        double s2 = s * s;
        double s3 = s2 * s;
        double h00 = (2 * s3) - (3 * s2) + 1;
        double h10 = (s3 - (2 * s2) + s) * SegmentSeconds;
        double h01 = (-2 * s3) + (3 * s2);
        double h11 = (s3 - s2) * SegmentSeconds;
        for (int at = 0; at < pose; at++)
        {
            double p0 = step.Point(segment, at);
            double p1 = step.Point(segment + 1, at);
            double m0 = segment == 0 ? step.FromTangent(at) : (p1 - step.Point(segment - 1, at)) / (2 * SegmentSeconds);
            double m1 = segment + 1 == Segments ? step.ToTangent(at) : (step.Point(segment + 2, at) - p0) / (2 * SegmentSeconds);
            displacement[at] = (h00 * p0) + (h10 * m0) + (h01 * p1) + (h11 * m1);
        }

        Second<double>(displacement, pose);
    }

    /// <summary>Each primary's nearest primaries, <see cref="SecondariesPerPrimary"/> each: the secondaries' formula.</summary>
    private static int[] Secondaries(float[] rest)
    {
        int primaries = rest.Length / 3;
        var of = new int[primaries * SecondariesPerPrimary];
        Span<double> distance = stackalloc double[SecondariesPerPrimary];
        for (int point = 0; point < primaries; point++)
        {
            OrbNearest.Find<float>(rest, rest[point * 3], rest[(point * 3) + 1], rest[(point * 3) + 2], point, of.AsSpan(point * SecondariesPerPrimary, SecondariesPerPrimary), distance);
        }

        return of;
    }

    /// <summary>Calculates the secondaries from the primaries, in place after them: two thirds of each primary, a third of its neighbour.</summary>
    private void Second<T>(Span<T> values, int pose)
        where T : System.Numerics.IFloatingPoint<T>
    {
        T two = T.CreateChecked(2.0 / 3);
        T one = T.CreateChecked(1.0 / 3);
        for (int secondary = 0; secondary < _secondaryOf.Length; secondary++)
        {
            int point = secondary / SecondariesPerPrimary * 3;
            int other = _secondaryOf[secondary] * 3;
            int at = pose + (secondary * 3);
            for (int axis = 0; axis < 3; axis++)
            {
                values[at + axis] = (two * values[point + axis]) + (one * values[other + axis]);
            }
        }
    }

    /// <summary>One route of a step, read straight from the stored keyframes and bows.</summary>
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    private readonly ref struct Step
    {
        private readonly ReadOnlySpan<float> _poses;
        private readonly ReadOnlySpan<float> _tangents;
        private readonly ReadOnlySpan<sbyte> _bows;
        private readonly int _from;
        private readonly int _to;
        private readonly int _first;
        private readonly double _bowScale;

        internal Step(ReadOnlySpan<float> poses, ReadOnlySpan<float> tangents, ReadOnlySpan<sbyte> bows, int from, int to, int first, double bowScale)
        {
            _poses = poses;
            _tangents = tangents;
            _bows = bows;
            _from = from;
            _to = to;
            _first = first;
            _bowScale = bowScale;
        }

        internal double FromTangent(int at) => _tangents[_from + at];

        internal double ToTangent(int at) => _tangents[_to + at];

        /// <summary>One of the route's points: its start keyframe, a point of the bowed path, or its end keyframe.</summary>
        internal double Point(int index, int at)
        {
            if (index == 0)
            {
                return _poses[_from + at];
            }

            if (index == Segments)
            {
                return _poses[_to + at];
            }

            double[] w = SampleWeights[index];
            return (w[0] * _poses[_from + at]) + (w[1] * _tangents[_from + at]) + (w[2] * _poses[_to + at]) + (w[3] * _tangents[_to + at])
                + (w[4] * _bowScale * _bows[_first + at]);
        }
    }
}
