// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using SkiaSharp;

namespace Denice.Desktop.Frames;

/// <summary>
/// Strips built on one thread and held, in the order they were built, until one thread gathers them all for drawing
/// (<see cref="OrbLines.Add(OrbStrips)"/>): so many threads can each build their own share of a frame's strips at once,
/// and the frame's strips, gathered share by share in a fixed order, are the same as if one thread had built them all.
/// Its room is made once, for the most strips a share builds each cut its most times (<see cref="OrbStripBuilder"/>'s
/// most cuts), so <see cref="Keep"/> is [AllocationFree] and DN0118 checks it.
/// </summary>
internal sealed class OrbStrips : OrbStripBuilder
{
    private readonly SKPoint[] _edges;
    private readonly SKColor[] _colors;
    private readonly int[] _lengths;
    private int _vertices;
    private int _count;

    private OrbStrips(int places, int strips, int mostCuts)
        : base(places, mostCuts)
    {
        // A cut ends a piece on a slice's edge and starts the next on it: each cut adds one piece and two places.
        _edges = new SKPoint[strips * (places + (2 * mostCuts)) * Across];
        _colors = new SKColor[_edges.Length];
        _lengths = new int[strips * (mostCuts + 1)];
    }

    /// <summary>Gets each strip held, its vertices one after another.</summary>
    internal ReadOnlySpan<SKPoint> Edges => _edges.AsSpan(0, _vertices);

    /// <summary>Gets each held vertex's colour.</summary>
    internal ReadOnlySpan<SKColor> Colors => _colors.AsSpan(0, _vertices);

    /// <summary>Gets how many vertices each strip held has, in the order they were built.</summary>
    internal ReadOnlySpan<int> Lengths => _lengths.AsSpan(0, _count);

    /// <summary>Creates room for strips.</summary>
    /// <param name="places">The most places along a strip, at least 2.</param>
    /// <param name="strips">The most strips one frame builds here.</param>
    /// <param name="mostCuts">The most cuts one strip takes.</param>
    /// <returns>The empty strips.</returns>
    internal static OrbStrips Create(int places, int strips, int mostCuts)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(strips);
        return new OrbStrips(places, strips, mostCuts);
    }

    /// <summary>Empties the strips held, keeping their room.</summary>
    internal void Clear()
    {
        _vertices = 0;
        _count = 0;
    }

    /// <summary>Holds a finished strip after the others.</summary>
    /// <param name="edges">Its vertices.</param>
    /// <param name="colors">Their colours.</param>
    /// <exception cref="InvalidOperationException">A frame built more strips than the room was made for.</exception>
    [AllocationFree]
    protected override void Keep(ReadOnlySpan<SKPoint> edges, ReadOnlySpan<SKColor> colors)
    {
        if (_vertices + edges.Length > _edges.Length || _count == _lengths.Length)
        {
            throw new InvalidOperationException("A frame built more strips than its share's room was made for.");
        }

        edges.CopyTo(_edges.AsSpan(_vertices));
        colors.CopyTo(_colors.AsSpan(_vertices));
        _vertices += edges.Length;
        _lengths[_count++] = edges.Length;
    }
}
