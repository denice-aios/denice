// Copyright (c) Denice.ai. All rights reserved.

using SkiaSharp;

namespace Denice.Desktop.Frames;

/// <summary>
/// The orb's lines (the crust's links) and its ribbons (the fog's trails of light), gathered each frame and drawn in a few
/// batched calls instead of one call each. Each is a feathered strip through its places: full light along its middle and
/// none at its edges, its half-width out on each side, so a line carries the light of an antialiased line of that width
/// and a ribbon's light falls off softly across it (Skia's own strokes cannot change width along their length). A line is
/// a strip of two places; a ribbon's places each have their own width and light, so it can taper and fade. The strips add
/// their light as the orb's lines do. The room for a frame's strips is split evenly into batches of at most 15,000 vertices,
/// small enough that the room a frame leaves empty costs little, as Skia copies every vertex of each batch it is handed;
/// a batch's arrays are kept from frame to frame, its empty room holds strips of no area, which draw nothing, and a batch a
/// frame leaves empty is not handed over.
/// </summary>
internal sealed class OrbLines
{
    /// <summary>The most lines (strips of two places) one draw call takes.</summary>
    internal const int BatchLines = BatchVertices / (2 * Across);

    private const int BatchVertices = 15000;
    private const int Across = 3;
    private const int IndicesPerSegment = 12;
    private readonly SKPoint[][] _positions;
    private readonly SKColor[][] _colors;
    private readonly ushort[] _indices;
    private readonly int _places;
    private readonly int _perBatch;
    private readonly int _capacity;
    private int _count;

    private OrbLines(int capacity, int places)
    {
        _capacity = capacity;
        _places = places;
        int most = BatchVertices / (places * Across);
        int batches = (capacity + most - 1) / most;
        _perBatch = (capacity + batches - 1) / batches;
        _indices = Indices(places, _perBatch);
        _positions = new SKPoint[batches][];
        _colors = new SKColor[batches][];
        for (int batch = 0; batch < batches; batch++)
        {
            _positions[batch] = new SKPoint[_perBatch * places * Across];
            _colors[batch] = new SKColor[_perBatch * places * Across];
        }
    }

    /// <summary>Gets the strips gathered since the last draw.</summary>
    internal int Count => _count;

    /// <summary>Gets the strips one draw call takes.</summary>
    internal int PerBatch => _perBatch;

    /// <summary>Gets the vertices the last draw handed to Skia: every batch it drew, whole.</summary>
    internal int Handed { get; private set; }

    /// <summary>Creates room for a frame's lines.</summary>
    /// <param name="capacity">The most lines one frame draws.</param>
    /// <returns>The empty lines.</returns>
    internal static OrbLines Create(int capacity) => Create(capacity, 2);

    /// <summary>Creates room for a frame's strips, each through the same number of places.</summary>
    /// <param name="capacity">The most strips one frame draws.</param>
    /// <param name="places">The places along each strip, at least 2.</param>
    /// <returns>The empty strips.</returns>
    internal static OrbLines Create(int capacity, int places)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        ArgumentOutOfRangeException.ThrowIfLessThan(places, 2);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(places, BatchVertices / Across);
        return new OrbLines(capacity, places);
    }

    /// <summary>Adds one line, unless the frame's room is full.</summary>
    /// <param name="from">The line's start, in scene coordinates.</param>
    /// <param name="to">The line's end, in scene coordinates.</param>
    /// <param name="width">The line's width, in scene coordinates.</param>
    /// <param name="color">The line's colour and light along its middle.</param>
    internal void Add(SKPoint from, SKPoint to, float width, SKColor color) => Add([from, to], [width, width], [color, color]);

    /// <summary>
    /// Adds one strip through its places, unless the frame's room is full. Each place is widened across the strip's way
    /// there (the way from the place before to the place after); where the way has no length, the strip has no width.
    /// </summary>
    /// <param name="places">The strip's places, in scene coordinates, as many as the strips were made with.</param>
    /// <param name="halfWidths">The strip's half-width at each place, in scene coordinates.</param>
    /// <param name="colors">The strip's colour and light along its middle at each place.</param>
    internal void Add(ReadOnlySpan<SKPoint> places, ReadOnlySpan<float> halfWidths, ReadOnlySpan<SKColor> colors)
    {
        if (places.Length != _places || halfWidths.Length != _places || colors.Length != _places)
        {
            throw new ArgumentException("A strip has the places the strips were made with.", nameof(places));
        }

        if (_count == _capacity)
        {
            return;
        }

        SKPoint[] positions = _positions[_count / _perBatch];
        SKColor[] colours = _colors[_count / _perBatch];
        int at = (_count % _perBatch) * _places * Across;
        for (int place = 0; place < _places; place++)
        {
            SKPoint before = places[Math.Max(0, place - 1)];
            SKPoint after = places[Math.Min(_places - 1, place + 1)];
            float dx = after.X - before.X;
            float dy = after.Y - before.Y;
            float length = MathF.Sqrt((dx * dx) + (dy * dy));
            float scale = length > 0 ? halfWidths[place] / length : 0;
            var normal = new SKPoint(-dy * scale, dx * scale);
            SKColor middle = colors[place];
            int v = at + (place * Across);
            positions[v] = places[place] - normal;
            positions[v + 1] = places[place];
            positions[v + 2] = places[place] + normal;
            colours[v] = middle.WithAlpha(0);
            colours[v + 1] = middle;
            colours[v + 2] = middle.WithAlpha(0);
        }

        _count++;
    }

    /// <summary>Draws the gathered strips, adding their light, and empties the frame's room.</summary>
    /// <param name="canvas">The destination canvas, in scene coordinates.</param>
    /// <param name="paint">The paint whose blend adds the light.</param>
    internal void Draw(SKCanvas canvas, SKPaint paint)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        ArgumentNullException.ThrowIfNull(paint);
        int vertices = _places * Across;
        Handed = 0;
        for (int batch = 0; batch * _perBatch < _count; batch++)
        {
            int strips = Math.Min(_perBatch, _count - (batch * _perBatch));
            Array.Clear(_positions[batch], strips * vertices, (_perBatch - strips) * vertices);

            // The vertices' own colours are the light (Dst keeps them); the paint adds it to the frame.
            canvas.DrawVertices(SKVertexMode.Triangles, _positions[batch], null, _colors[batch], SKBlendMode.Dst, _indices, paint);
            Handed += _positions[batch].Length;
        }

        _count = 0;
    }

    /// <summary>One batch's triangles: each segment of a strip is two quads, edge to middle on each side.</summary>
    private static ushort[] Indices(int places, int strips)
    {
        int segments = places - 1;
        var indices = new ushort[strips * segments * IndicesPerSegment];
        ReadOnlySpan<int> quads = [0, 1, 3, 1, 4, 3, 1, 2, 4, 2, 5, 4];
        int at = 0;
        for (int strip = 0; strip < strips; strip++)
        {
            for (int segment = 0; segment < segments; segment++)
            {
                int v = ((strip * places) + segment) * Across;
                for (int corner = 0; corner < IndicesPerSegment; corner++)
                {
                    indices[at++] = (ushort)(v + quads[corner]);
                }
            }
        }

        return indices;
    }
}
