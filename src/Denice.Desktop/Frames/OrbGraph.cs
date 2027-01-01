// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Frames;

/// <summary>
/// The orb's motion graph, shared by both rigs (<see cref="OrbRig"/>): its keyframes, 10 frames apart (Tim: "KeyFrames every
/// 10 frames"), and its edges (<see cref="OrbEdge"/>), each one 10-frame step from one keyframe to another. Every other
/// keyframe of a walk, 20 frames apart, is shared with Degraded and every other expression ("every OTERH KeyFrame alinges
/// the two modes"). The boot clips are chains of steps; the idle orb walks a ring of keyframes.
/// </summary>
internal sealed class OrbGraph
{
    /// <summary>The frames between keyframes: every step is this long.</summary>
    internal const int KeyFrames = 10;

    /// <summary>The seconds between keyframes.</summary>
    internal const double KeySeconds = (double)KeyFrames / OrbOpening.FramesPerSecond;

    /// <summary>The keyframes between shared keyframes: Degraded and every other expression go in and out only there.</summary>
    internal const int SharedEvery = 2;

    private readonly OrbEdge[] _edges;

    private OrbGraph(int keys, OrbEdge[] edges)
    {
        KeyCount = keys;
        _edges = edges;
    }

    /// <summary>Gets the keyframes.</summary>
    internal int KeyCount { get; }

    /// <summary>Gets the edges.</summary>
    internal ReadOnlySpan<OrbEdge> Edges => _edges;

    /// <summary>Creates the graph, checking that every edge joins two of its keyframes.</summary>
    /// <param name="keys">The keyframes.</param>
    /// <param name="edges">The edges.</param>
    /// <returns>The graph.</returns>
    /// <exception cref="InvalidDataException">An edge names a keyframe the graph does not have, or there is none.</exception>
    internal static OrbGraph Create(int keys, OrbEdge[] edges)
    {
        ArgumentNullException.ThrowIfNull(edges);
        if (keys <= 0 || edges.Length == 0 || !edges.All(edge => edge.From >= 0 && edge.From < keys && edge.To >= 0 && edge.To < keys))
        {
            throw new InvalidDataException("The orb's motion graph does not line up: its edges and keyframes disagree.");
        }

        return new OrbGraph(keys, edges);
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
    internal int FindEdge(OrbClip clip, int from) =>
        TryFindEdge(clip, from, out int edge) ? edge : throw new InvalidDataException($"The orb's motion graph has no {clip} clip from keyframe {from}.");

    /// <summary>Finds the edge of a kind that leaves a keyframe, if there is one.</summary>
    /// <param name="clip">The clip's kind.</param>
    /// <param name="from">The keyframe it leaves.</param>
    /// <param name="edge">The edge's index, or -1 when none leaves the keyframe.</param>
    /// <returns>Whether an edge of that kind leaves the keyframe.</returns>
    internal bool TryFindEdge(OrbClip clip, int from, out int edge)
    {
        for (edge = 0; edge < _edges.Length; edge++)
        {
            if (_edges[edge].Clip == clip && _edges[edge].From == from)
            {
                return true;
            }
        }

        edge = -1;
        return false;
    }
}
