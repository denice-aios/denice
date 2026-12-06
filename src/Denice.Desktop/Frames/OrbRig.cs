// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Frames;

/// <summary>
/// The orb's rig and motion graph, baked ahead of time (<see cref="OrbMotionBake"/>): a few control points that move the
/// whole sphere; the keyframes, poses of the control points that are locked frames every clip lines up on; and the graph's
/// edges (<see cref="OrbEdge"/>), each a clip from one keyframe to another with its stored routes. A route is one variation
/// of its clip, with its own length: one curve per control point, two cubic Hermite halves through a mid point, leaving and
/// reaching each keyframe with that keyframe's one tangent, so every route through a keyframe joins the next one smoothly.
/// Every keyframe holds the same control points in the same order, so other animations join the graph by adding edges.
/// Displacements are in the orb's units from each control point's rest; tangents are per second. Playback only evaluates
/// the curves (<see cref="Evaluate"/>); nothing is searched or simulated.
/// </summary>
internal sealed class OrbRig
{
    private readonly float[] _controlRest;
    private readonly float[] _keyPose;
    private readonly float[] _keyTangent;
    private readonly OrbEdge[] _edges;
    private readonly float[] _routeSeconds;
    private readonly float[] _routeMid;
    private readonly float[] _routeMidTangent;

    private OrbRig(float[] controlRest, float[] keyPose, float[] keyTangent, OrbEdge[] edges, float[] routeSeconds, float[] routeMid, float[] routeMidTangent)
    {
        _controlRest = controlRest;
        _keyPose = keyPose;
        _keyTangent = keyTangent;
        _edges = edges;
        _routeSeconds = routeSeconds;
        _routeMid = routeMid;
        _routeMidTangent = routeMidTangent;
    }

    /// <summary>Gets the control points.</summary>
    internal int ControlCount => _controlRest.Length / 3;

    /// <summary>Gets the keyframes.</summary>
    internal int KeyCount => _keyPose.Length / _controlRest.Length;

    /// <summary>Gets the control points' rest positions: x, y and z for each, in the orb's units.</summary>
    internal ReadOnlySpan<float> ControlRest => _controlRest;

    /// <summary>Gets each keyframe's pose: the control points' displacements, x, y and z for each.</summary>
    internal ReadOnlySpan<float> KeyPoses => _keyPose;

    /// <summary>Gets each keyframe's tangent: the control points' velocities, per second.</summary>
    internal ReadOnlySpan<float> KeyTangents => _keyTangent;

    /// <summary>Gets the motion graph's edges.</summary>
    internal ReadOnlySpan<OrbEdge> Edges => _edges;

    /// <summary>Gets each route's length in seconds, routes in edge order.</summary>
    internal ReadOnlySpan<float> RouteSeconds => _routeSeconds;

    /// <summary>Gets each route's mid point per control point, routes in edge order.</summary>
    internal ReadOnlySpan<float> RouteMids => _routeMid;

    /// <summary>Gets each route's tangent at its mid point per control point, per second.</summary>
    internal ReadOnlySpan<float> RouteMidTangents => _routeMidTangent;

    /// <summary>Creates a rig from its stored parts, checking that they line up.</summary>
    /// <param name="controlRest">The control points' rest positions.</param>
    /// <param name="keyPose">The keyframes' poses.</param>
    /// <param name="keyTangent">The keyframes' tangents.</param>
    /// <param name="edges">The motion graph's edges.</param>
    /// <param name="routeSeconds">Each route's length in seconds.</param>
    /// <param name="routeMid">Each route's mid points.</param>
    /// <param name="routeMidTangent">Each route's mid tangents.</param>
    /// <returns>The rig.</returns>
    /// <exception cref="InvalidDataException">The parts do not line up.</exception>
    internal static OrbRig Create(float[] controlRest, float[] keyPose, float[] keyTangent, OrbEdge[] edges, float[] routeSeconds, float[] routeMid, float[] routeMidTangent)
    {
        ArgumentNullException.ThrowIfNull(controlRest);
        ArgumentNullException.ThrowIfNull(keyPose);
        ArgumentNullException.ThrowIfNull(keyTangent);
        ArgumentNullException.ThrowIfNull(edges);
        ArgumentNullException.ThrowIfNull(routeSeconds);
        ArgumentNullException.ThrowIfNull(routeMid);
        ArgumentNullException.ThrowIfNull(routeMidTangent);
        int pose = controlRest.Length;
        bool lined = pose > 0 && pose % 3 == 0 && keyPose.Length > 0 && keyPose.Length % pose == 0 && keyTangent.Length == keyPose.Length
            && edges.Length > 0 && routeMid.Length == routeSeconds.Length * pose && routeMidTangent.Length == routeMid.Length
            && routeSeconds.All(seconds => seconds > 0);
        int keys = lined ? keyPose.Length / pose : 0;
        int next = 0;
        foreach (OrbEdge edge in edges)
        {
            lined &= edge.From >= 0 && edge.From < keys && edge.To >= 0 && edge.To < keys && edge.Routes > 0 && edge.FirstRoute == next;
            next += edge.Routes;
        }

        if (!lined || next != routeSeconds.Length)
        {
            throw new InvalidDataException("The orb's rig does not line up: its keyframes, edges and routes disagree.");
        }

        return new OrbRig(controlRest, keyPose, keyTangent, edges, routeSeconds, routeMid, routeMidTangent);
    }

    /// <summary>Finds the first edge of a kind.</summary>
    /// <param name="clip">The clip's kind.</param>
    /// <returns>The edge's index.</returns>
    /// <exception cref="InvalidDataException">The motion graph has no edge of that kind.</exception>
    internal int FindEdge(OrbClip clip)
    {
        for (int edge = 0; edge < _edges.Length; edge++)
        {
            if (_edges[edge].Clip == clip)
            {
                return edge;
            }
        }

        throw new InvalidDataException($"The orb's motion graph has no {clip} clip.");
    }

    /// <summary>Finds the edge of a kind that leaves a keyframe.</summary>
    /// <param name="clip">The clip's kind.</param>
    /// <param name="from">The keyframe it leaves.</param>
    /// <returns>The edge's index.</returns>
    /// <exception cref="InvalidDataException">No edge of that kind leaves the keyframe.</exception>
    internal int FindEdge(OrbClip clip, int from)
    {
        for (int edge = 0; edge < _edges.Length; edge++)
        {
            if (_edges[edge].Clip == clip && _edges[edge].From == from)
            {
                return edge;
            }
        }

        throw new InvalidDataException($"The orb's motion graph has no {clip} clip from keyframe {from}.");
    }

    /// <summary>Gets one route's length.</summary>
    /// <param name="edge">The edge.</param>
    /// <param name="route">The edge's route.</param>
    /// <returns>The route's length in seconds.</returns>
    internal double Seconds(int edge, int route) => _routeSeconds[_edges[edge].FirstRoute + route];

    /// <summary>Evaluates one route of an edge: every control point's displacement at a time of the clip.</summary>
    /// <param name="edge">The edge.</param>
    /// <param name="route">The edge's route.</param>
    /// <param name="seconds">The time into the clip, clamped to its length.</param>
    /// <param name="displacement">The control points' displacements, x, y and z for each.</param>
    internal void Evaluate(int edge, int route, double seconds, Span<double> displacement)
    {
        int pose = _controlRest.Length;
        OrbEdge played = _edges[edge];
        int global = played.FirstRoute + route;
        int from = played.From * pose;
        int to = played.To * pose;
        int mid = global * pose;
        double half = _routeSeconds[global] / 2;
        double s = Math.Clamp(seconds / half, 0, 2);
        bool second = s >= 1;
        if (second)
        {
            s -= 1;
        }

        double s2 = s * s;
        double s3 = s2 * s;
        double h00 = (2 * s3) - (3 * s2) + 1;
        double h10 = (s3 - (2 * s2) + s) * half;
        double h01 = (-2 * s3) + (3 * s2);
        double h11 = (s3 - s2) * half;
        for (int at = 0; at < pose; at++)
        {
            displacement[at] = second
                ? (h00 * _routeMid[mid + at]) + (h10 * _routeMidTangent[mid + at]) + (h01 * _keyPose[to + at]) + (h11 * _keyTangent[to + at])
                : (h00 * _keyPose[from + at]) + (h10 * _keyTangent[from + at]) + (h01 * _routeMid[mid + at]) + (h11 * _routeMidTangent[mid + at]);
        }
    }
}
