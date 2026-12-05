// Copyright (c) Denice.ai. All rights reserved.

using SkiaSharp;

namespace Denice.Desktop.Frames;

/// <summary>
/// The orb's lines (its filaments and the crust's links), gathered each frame and drawn in a few batched calls instead of
/// one call each. Each line is a feathered strip: full light along the line and none at its edges, one line width out on
/// each side, so it carries the light of an antialiased line of that width. The strips add their light as the orb's lines
/// do. A batch holds at most <see cref="BatchLines"/> lines, the most one call's 16-bit indexes reach; its arrays are
/// kept from frame to frame, and the room a frame leaves empty holds lines of no length, which draw nothing.
/// </summary>
internal sealed class OrbLines
{
    /// <summary>The lines one draw call takes.</summary>
    internal const int BatchLines = 10000;

    private const int VerticesPerLine = 6;
    private const int IndicesPerLine = 12;
    private static readonly ushort[] BatchIndices = Indices();
    private readonly SKPoint[][] _positions;
    private readonly SKColor[][] _colors;
    private readonly int _capacity;
    private int _count;

    private OrbLines(int capacity)
    {
        _capacity = capacity;
        int batches = (capacity + BatchLines - 1) / BatchLines;
        _positions = new SKPoint[batches][];
        _colors = new SKColor[batches][];
        for (int batch = 0; batch < batches; batch++)
        {
            _positions[batch] = new SKPoint[BatchLines * VerticesPerLine];
            _colors[batch] = new SKColor[BatchLines * VerticesPerLine];
        }
    }

    /// <summary>Gets the lines gathered since the last draw.</summary>
    internal int Count => _count;

    /// <summary>Creates room for a frame's lines.</summary>
    /// <param name="capacity">The most lines one frame draws.</param>
    /// <returns>The empty lines.</returns>
    internal static OrbLines Create(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        return new OrbLines(capacity);
    }

    /// <summary>Adds one line, unless the frame's room is full.</summary>
    /// <param name="from">The line's start, in scene coordinates.</param>
    /// <param name="to">The line's end, in scene coordinates.</param>
    /// <param name="width">The line's width, in scene coordinates.</param>
    /// <param name="color">The line's colour and light along its middle.</param>
    internal void Add(SKPoint from, SKPoint to, float width, SKColor color)
    {
        if (_count == _capacity)
        {
            return;
        }

        float dx = to.X - from.X;
        float dy = to.Y - from.Y;
        float length = MathF.Sqrt((dx * dx) + (dy * dy));
        float scale = length > 0 ? width / length : 0;
        var normal = new SKPoint(-dy * scale, dx * scale);
        SKColor edge = color.WithAlpha(0);
        SKPoint[] positions = _positions[_count / BatchLines];
        SKColor[] colors = _colors[_count / BatchLines];
        int at = (_count % BatchLines) * VerticesPerLine;
        positions[at] = from - normal;
        positions[at + 1] = from;
        positions[at + 2] = from + normal;
        positions[at + 3] = to - normal;
        positions[at + 4] = to;
        positions[at + 5] = to + normal;
        colors[at] = edge;
        colors[at + 1] = color;
        colors[at + 2] = edge;
        colors[at + 3] = edge;
        colors[at + 4] = color;
        colors[at + 5] = edge;
        _count++;
    }

    /// <summary>Draws the gathered lines, adding their light, and empties the frame's room.</summary>
    /// <param name="canvas">The destination canvas, in scene coordinates.</param>
    /// <param name="paint">The paint whose blend adds the light.</param>
    internal void Draw(SKCanvas canvas, SKPaint paint)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        ArgumentNullException.ThrowIfNull(paint);
        for (int batch = 0; batch * BatchLines < _count; batch++)
        {
            int lines = Math.Min(BatchLines, _count - (batch * BatchLines));
            Array.Clear(_positions[batch], lines * VerticesPerLine, (BatchLines - lines) * VerticesPerLine);

            // The vertices' own colours are the light (Dst keeps them); the paint adds it to the frame.
            canvas.DrawVertices(SKVertexMode.Triangles, _positions[batch], null, _colors[batch], SKBlendMode.Dst, BatchIndices, paint);
        }

        _count = 0;
    }

    /// <summary>One batch's triangles: each line's strip is two quads, edge to middle on each side.</summary>
    private static ushort[] Indices()
    {
        var indices = new ushort[BatchLines * IndicesPerLine];
        for (int line = 0; line < BatchLines; line++)
        {
            int v = line * VerticesPerLine;
            int at = line * IndicesPerLine;
            ReadOnlySpan<int> strip = [0, 1, 3, 1, 4, 3, 1, 2, 4, 2, 5, 4];
            for (int corner = 0; corner < IndicesPerLine; corner++)
            {
                indices[at + corner] = (ushort)(v + strip[corner]);
            }
        }

        return indices;
    }
}
