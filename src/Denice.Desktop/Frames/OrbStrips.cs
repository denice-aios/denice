// Copyright (c) Denice.ai. All rights reserved.

using SkiaSharp;

namespace Denice.Desktop.Frames;

/// <summary>
/// Strips built on one thread and held, in the order they were built, until one thread gathers them all for drawing
/// (<see cref="OrbLines.Add(OrbStrips)"/>): so many threads can each build their own share of a frame's strips at once,
/// and the frame's strips, gathered share by share in a fixed order, are the same as if one thread had built them all.
/// Its room grows when a frame needs more, and is kept from frame to frame, so a frame like the last allocates nothing.
/// </summary>
internal sealed class OrbStrips : OrbStripBuilder
{
    private SKPoint[] _edges;
    private SKColor[] _colors;
    private int[] _lengths;
    private int _vertices;
    private int _count;

    private OrbStrips(int places, int strips)
        : base(places)
    {
        _edges = new SKPoint[strips * places * Across];
        _colors = new SKColor[_edges.Length];
        _lengths = new int[strips];
    }

    /// <summary>Gets each strip held, its vertices one after another.</summary>
    internal ReadOnlySpan<SKPoint> Edges => _edges.AsSpan(0, _vertices);

    /// <summary>Gets each held vertex's colour.</summary>
    internal ReadOnlySpan<SKColor> Colors => _colors.AsSpan(0, _vertices);

    /// <summary>Gets how many vertices each strip held has, in the order they were built.</summary>
    internal ReadOnlySpan<int> Lengths => _lengths.AsSpan(0, _count);

    /// <summary>Creates room for strips.</summary>
    /// <param name="places">The most places along a strip, at least 2.</param>
    /// <param name="strips">The strips of the most places to make room for at first; more room is made when needed.</param>
    /// <returns>The empty strips.</returns>
    internal static OrbStrips Create(int places, int strips)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(strips);
        return new OrbStrips(places, strips);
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
    protected override void Keep(ReadOnlySpan<SKPoint> edges, ReadOnlySpan<SKColor> colors)
    {
        if (_vertices + edges.Length > _edges.Length)
        {
            Array.Resize(ref _edges, Math.Max(_edges.Length * 2, _vertices + edges.Length));
            Array.Resize(ref _colors, _edges.Length);
        }

        if (_count == _lengths.Length)
        {
            Array.Resize(ref _lengths, _lengths.Length * 2);
        }

        edges.CopyTo(_edges.AsSpan(_vertices));
        colors.CopyTo(_colors.AsSpan(_vertices));
        _vertices += edges.Length;
        _lengths[_count++] = edges.Length;
    }
}
