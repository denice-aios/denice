// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Frames;

/// <summary>
/// One of the orb's two rigs, baked ahead of time (<see cref="OrbMotionBake"/>): the core rig, which the core's points and
/// the mark follow, or the shell rig, which the sphere and the crust follow (Tim: "BUT THE key is they are different only
/// the modifies get applied the same"). A rig has primary control points, stored, and secondary ones calculated from them:
/// each primary gives <see cref="SecondariesPerPrimary"/>, a third of the way toward each of its nearest primaries, moved
/// by the same share of the two. Each keyframe of the motion graph (<see cref="OrbGraph"/>) poses the primaries and gives
/// each one tangent; each edge has the rig's own stored routes, each route <see cref="Samples"/> samples of every primary
/// between the edge's keyframes. A route is evaluated as a smooth curve through its keyframes and its samples, leaving and
/// reaching each keyframe along that keyframe's one tangent, so every route through a keyframe joins the next one
/// smoothly. Displacements are in the orb's units from each control point's rest; tangents are per second.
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
    private readonly float[] _samples;

    private OrbRig(OrbGraph graph, float[] primaryRest, float[] keyPose, float[] keyTangent, int routes, float[] samples)
    {
        _graph = graph;
        _primaryRest = primaryRest;
        _keyPose = keyPose;
        _keyTangent = keyTangent;
        Routes = routes;
        _samples = samples;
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

    /// <summary>Gets every route's samples: per edge, per route, per sample, the primaries' displacements.</summary>
    internal ReadOnlySpan<float> RouteSamples => _samples;

    /// <summary>Creates a rig from its stored parts, checking that they line up.</summary>
    /// <param name="graph">The motion graph.</param>
    /// <param name="primaryRest">The primaries' rest positions.</param>
    /// <param name="keyPose">The keyframes' poses.</param>
    /// <param name="keyTangent">The keyframes' tangents.</param>
    /// <param name="routes">The routes stored for each edge.</param>
    /// <param name="samples">Every route's samples.</param>
    /// <returns>The rig.</returns>
    /// <exception cref="InvalidDataException">The parts do not line up.</exception>
    internal static OrbRig Create(OrbGraph graph, float[] primaryRest, float[] keyPose, float[] keyTangent, int routes, float[] samples)
    {
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentNullException.ThrowIfNull(primaryRest);
        ArgumentNullException.ThrowIfNull(keyPose);
        ArgumentNullException.ThrowIfNull(keyTangent);
        ArgumentNullException.ThrowIfNull(samples);
        int pose = primaryRest.Length;
        bool lined = pose / 3 > SecondariesPerPrimary && pose % 3 == 0 && keyPose.Length == graph.KeyCount * pose && keyTangent.Length == keyPose.Length
            && routes > 0 && samples.Length == (long)graph.Edges.Length * routes * Samples * pose;
        if (!lined)
        {
            throw new InvalidDataException("The orb's rig does not line up: its keyframes, edges and routes disagree.");
        }

        return new OrbRig(graph, primaryRest, keyPose, keyTangent, routes, samples);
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
        int from = played.From * pose;
        int to = played.To * pose;
        int first = ((edge * Routes) + route) * Samples * pose;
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
            double p0 = Point(segment, at, from, to, first, pose);
            double p1 = Point(segment + 1, at, from, to, first, pose);
            double m0 = segment == 0 ? _keyTangent[from + at] : (p1 - Point(segment - 1, at, from, to, first, pose)) / (2 * SegmentSeconds);
            double m1 = segment + 1 == Segments ? _keyTangent[to + at] : (Point(segment + 2, at, from, to, first, pose) - p0) / (2 * SegmentSeconds);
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

    /// <summary>One of a route's points: its start keyframe, a sample, or its end keyframe.</summary>
    private double Point(int index, int at, int from, int to, int first, int pose) => index switch
    {
        0 => _keyPose[from + at],
        Segments => _keyPose[to + at],
        _ => _samples[first + ((index - 1) * pose) + at],
    };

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
}
