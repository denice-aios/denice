// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Frames;

/// <summary>
/// One of the orb's two rigs, baked ahead of time (<see cref="OrbMotionBake"/>): the core rig, which the core's points and
/// the mark follow, or the shell rig, which the sphere and the crust follow (Tim: "BUT THE key is they are different only
/// the modifies get applied the same"). A rig has primary control points, stored, and secondary ones calculated from them:
/// each primary gives <see cref="SecondariesPerPrimary"/>, a third of the way toward each of its nearest primaries, moved
/// by the same share of the two. Each keyframe of the motion graph (<see cref="OrbGraph"/>) poses the primaries and gives
/// each one tangent; each edge has the rig's own stored routes, each route <see cref="Samples"/> samples of every primary
/// between the edge's keyframes. A route's samples are not stored one by one: each is the smooth path between its keyframes
/// (<see cref="Hermite"/>, through their poses along their tangents) plus the route's own wander from it, and every wander
/// is a weighted sum of a small bank of shared motions (<see cref="OrbBasis"/>), so a route stores only its weights. A
/// route is evaluated as a smooth curve through its keyframes and its samples, leaving and reaching each keyframe along
/// that keyframe's one tangent, so every route through a keyframe joins the next one smoothly; the keyframes themselves
/// are stored exactly. Displacements are in the orb's units from each control point's rest; tangents are per second.
/// </summary>
internal sealed class OrbRig
{
    /// <summary>The samples stored for each route between its keyframes.</summary>
    internal const int Samples = 5;

    /// <summary>The secondary control points calculated from each primary one.</summary>
    internal const int SecondariesPerPrimary = 2;

    private const int Segments = Samples + 1;
    private const double SegmentSeconds = OrbGraph.KeySeconds / Segments;

    private readonly OrbGraph _graph;
    private readonly float[] _primaryRest;
    private readonly float[] _controlRest;
    private readonly int[] _secondaryOf;
    private readonly float[] _keyPose;
    private readonly float[] _keyTangent;
    private readonly OrbBasis _basis;
    private readonly float[] _weights;

    private OrbRig(OrbGraph graph, float[] primaryRest, float[] keyPose, float[] keyTangent, int routes, OrbBasis basis, float[] weights)
    {
        _graph = graph;
        _primaryRest = primaryRest;
        _keyPose = keyPose;
        _keyTangent = keyTangent;
        Routes = routes;
        _basis = basis;
        _weights = weights;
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

    /// <summary>Gets each keyframe's pose: the primaries' displacements, x, y and z for each.</summary>
    internal ReadOnlySpan<float> KeyPoses => _keyPose;

    /// <summary>Gets each keyframe's tangent: the primaries' velocities, per second.</summary>
    internal ReadOnlySpan<float> KeyTangents => _keyTangent;

    /// <summary>Gets the shared motions every route's wander is made from.</summary>
    internal OrbBasis Basis => _basis;

    /// <summary>Gets every route's weights: per edge, per route, per shared motion, the primaries' coordinates.</summary>
    internal ReadOnlySpan<float> RouteWeights => _weights;

    /// <summary>Creates a rig from its stored parts, checking that they line up.</summary>
    /// <param name="graph">The motion graph.</param>
    /// <param name="primaryRest">The primaries' rest positions.</param>
    /// <param name="keyPose">The keyframes' poses.</param>
    /// <param name="keyTangent">The keyframes' tangents.</param>
    /// <param name="routes">The routes stored for each edge.</param>
    /// <param name="basis">The shared motions, over a route's samples.</param>
    /// <param name="weights">Every route's weights.</param>
    /// <returns>The rig.</returns>
    /// <exception cref="InvalidDataException">The parts do not line up.</exception>
    internal static OrbRig Create(OrbGraph graph, float[] primaryRest, float[] keyPose, float[] keyTangent, int routes, OrbBasis basis, float[] weights)
    {
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentNullException.ThrowIfNull(primaryRest);
        ArgumentNullException.ThrowIfNull(keyPose);
        ArgumentNullException.ThrowIfNull(keyTangent);
        ArgumentNullException.ThrowIfNull(basis);
        ArgumentNullException.ThrowIfNull(weights);
        int pose = primaryRest.Length;
        bool lined = pose / 3 > SecondariesPerPrimary && pose % 3 == 0 && keyPose.Length == graph.KeyCount * pose && keyTangent.Length == keyPose.Length
            && routes > 0 && basis.Length == Samples && weights.Length == (long)graph.Edges.Length * routes * basis.Count * pose;
        if (!lined)
        {
            throw new InvalidDataException("The orb's rig does not line up: its keyframes, edges and routes disagree.");
        }

        return new OrbRig(graph, primaryRest, keyPose, keyTangent, routes, basis, weights);
    }

    /// <summary>
    /// The smooth path between two keyframes at a share of the way (a cubic Hermite curve): it leaves the first pose along
    /// its tangent and reaches the second along its own.
    /// </summary>
    /// <param name="s">The share of the way, 0..1.</param>
    /// <param name="from">The first pose's value.</param>
    /// <param name="fromTangent">The first pose's tangent, per second.</param>
    /// <param name="to">The second pose's value.</param>
    /// <param name="toTangent">The second pose's tangent, per second.</param>
    /// <param name="seconds">The seconds the way takes.</param>
    /// <returns>The path's value.</returns>
    internal static double Hermite(double s, double from, double fromTangent, double to, double toTangent, double seconds)
    {
        double s2 = s * s;
        double s3 = s2 * s;
        return (((2 * s3) - (3 * s2) + 1) * from) + ((s3 - (2 * s2) + s) * seconds * fromTangent) + (((-2 * s3) + (3 * s2)) * to) + ((s3 - s2) * seconds * toTangent);
    }

    /// <summary>Gets a route sample's share of the way between its keyframes.</summary>
    /// <param name="sample">The sample, from 0.</param>
    /// <returns>The share.</returns>
    internal static double SampleShare(int sample) => (sample + 1.0) / Segments;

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
        int from = played.From * pose;
        int to = played.To * pose;
        var path = new Route(this, edge, route, played);
        double t = Math.Clamp(seconds / OrbGraph.KeySeconds, 0, 1) * Segments;
        int segment = Math.Min((int)t, Segments - 1);
        double s = t - segment;
        for (int at = 0; at < pose; at++)
        {
            double p0 = path.Point(segment, at);
            double p1 = path.Point(segment + 1, at);
            double m0 = segment == 0 ? _keyTangent[from + at] : (p1 - path.Point(segment - 1, at)) / (2 * SegmentSeconds);
            double m1 = segment + 1 == Segments ? _keyTangent[to + at] : (path.Point(segment + 2, at) - p0) / (2 * SegmentSeconds);
            displacement[at] = Hermite(s, p0, m0, p1, m1, SegmentSeconds);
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

    /// <summary>
    /// One route of one edge as it is evaluated: its points are its start keyframe, its samples (the smooth path between its
    /// keyframes plus its wander, the weighted sum of the shared motions) and its end keyframe.
    /// </summary>
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    private readonly ref struct Route
    {
        private readonly OrbRig _rig;
        private readonly int _from;
        private readonly int _to;
        private readonly int _weights;
        private readonly int _pose;

        internal Route(OrbRig rig, int edge, int route, OrbEdge played)
        {
            _rig = rig;
            _pose = rig._primaryRest.Length;
            _from = played.From * _pose;
            _to = played.To * _pose;
            _weights = ((edge * rig.Routes) + route) * rig._basis.Count * _pose;
        }

        /// <summary>One of the route's points for one coordinate: its start keyframe, a sample, or its end keyframe.</summary>
        internal double Point(int index, int at)
        {
            if (index == 0)
            {
                return _rig._keyPose[_from + at];
            }

            if (index == Segments)
            {
                return _rig._keyPose[_to + at];
            }

            OrbBasis basis = _rig._basis;
            double wander = 0;
            for (int curve = 0; curve < basis.Count; curve++)
            {
                wander += _rig._weights[_weights + (curve * _pose) + at] * (double)basis.Curves[(curve * basis.Length) + index - 1];
            }

            double path = Hermite(SampleShare(index - 1), _rig._keyPose[_from + at], _rig._keyTangent[_from + at], _rig._keyPose[_to + at], _rig._keyTangent[_to + at], OrbGraph.KeySeconds);
            return path + wander;
        }
    }
}
