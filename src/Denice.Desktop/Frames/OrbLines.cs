// Copyright (c) Denice.ai. All rights reserved.

using SkiaSharp;

namespace Denice.Desktop.Frames;

/// <summary>
/// The orb's lines (the crust's links) and its ribbons (the fog's trails of light), gathered each frame and drawn in a few
/// batched calls instead of one call each. Each is a feathered strip through its places: full light along its middle and
/// none at its edges, its half-width out on each side, so a line carries the light of an antialiased line of that width
/// and a ribbon's light falls off softly across it (Skia's own strokes cannot change width along their length). A strip
/// is two vertices across, one at each edge, each with the place's colour; the feather across it is a gradient the
/// vertices' texture places map onto, from none at one edge through full light at the middle to none at the other, so it
/// takes a third fewer vertices and half the triangles of a strip with a vertex at its middle. A line is
/// a strip of two places; a ribbon's places each have their own width and light, so it can taper and fade, and each
/// ribbon has as many places as it needs, up to the most the strips were made with (a straight run needs only its ends).
/// The strips add their light as the orb's lines do. The strips are packed one after another into batches small enough
/// that a frame hands Skia little more than the vertices it fills; their arrays are kept from frame to frame, and the room
/// a batch leaves empty holds triangles of no area, which draw nothing.
/// </summary>
internal sealed class OrbLines
{
    /// <summary>The lines (strips of two places) one draw call takes.</summary>
    internal const int BatchLines = BatchVertices / (2 * Across);

    // 3,072 places a batch: small enough that a frame's last, part-filled batch wastes little.
    private const int BatchVertices = 6144;
    private const int Across = 2;
    private const int IndicesPerSegment = 6;

    // The feather across a strip, on the vertices' texture places: 0 at one edge, 1 at the other.
    private static readonly SKShader Feather = SKShader.CreateLinearGradient(
        new SKPoint(0, 0),
        new SKPoint(1, 0),
        [SKColors.White.WithAlpha(0), SKColors.White, SKColors.White.WithAlpha(0)],
        [0, 0.5f, 1],
        SKShaderTileMode.Clamp);

    private static readonly SKPoint Edge = new(0, 0);
    private static readonly SKPoint OtherEdge = new(1, 0);
    private readonly List<Batch> _batches = [];
    private readonly int _places;
    private readonly int _capacity;
    private readonly int _indexRoom;
    private int _count;
    private int _batch;

    private OrbLines(int capacity, int places)
    {
        _capacity = capacity;
        _places = places;

        // A batch's segments: each of its places but each strip's first; the strips with the most places have the most.
        int placesInBatch = BatchVertices / Across;
        _indexRoom = (placesInBatch - (placesInBatch / places)) * IndicesPerSegment;
    }

    /// <summary>Gets the strips gathered since the last draw.</summary>
    internal int Count => _count;

    /// <summary>Gets the vertices the last <see cref="Draw"/> handed to Skia.</summary>
    internal int Handed { get; private set; }

    /// <summary>Gets the strips the last <see cref="Draw"/> drew.</summary>
    internal int Drawn { get; private set; }

    /// <summary>Gets the places the last <see cref="Draw"/>'s strips were drawn through.</summary>
    internal int DrawnPlaces { get; private set; }

    /// <summary>Creates room for a frame's lines.</summary>
    /// <param name="capacity">The most lines one frame draws.</param>
    /// <returns>The empty lines.</returns>
    internal static OrbLines Create(int capacity) => Create(capacity, 2);

    /// <summary>Creates room for a frame's strips, each through at most a number of places.</summary>
    /// <param name="capacity">The most strips one frame draws.</param>
    /// <param name="places">The most places along a strip, at least 2.</param>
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
    /// <param name="places">The strip's places, in scene coordinates: at least 2, at most as many as the strips were made with.</param>
    /// <param name="halfWidths">The strip's half-width at each place, in scene coordinates.</param>
    /// <param name="colors">The strip's colour and light along its middle at each place.</param>
    internal void Add(ReadOnlySpan<SKPoint> places, ReadOnlySpan<float> halfWidths, ReadOnlySpan<SKColor> colors)
    {
        int count = places.Length;
        if (count < 2 || count > _places || halfWidths.Length != count || colors.Length != count)
        {
            throw new ArgumentException("A strip has 2 to the strips' most places, each with its width and colour.", nameof(places));
        }

        if (_count == _capacity)
        {
            return;
        }

        Batch batch = Room(count);
        int first = batch.Vertices;
        for (int place = 0; place < count; place++)
        {
            SKPoint before = places[Math.Max(0, place - 1)];
            SKPoint after = places[Math.Min(count - 1, place + 1)];
            float dx = after.X - before.X;
            float dy = after.Y - before.Y;
            float length = MathF.Sqrt((dx * dx) + (dy * dy));
            float scale = length > 0 ? halfWidths[place] / length : 0;
            var normal = new SKPoint(-dy * scale, dx * scale);
            SKColor middle = colors[place];
            int v = first + (place * Across);
            batch.Positions[v] = places[place] - normal;
            batch.Positions[v + 1] = places[place] + normal;
            batch.Colors[v] = middle;
            batch.Colors[v + 1] = middle;
        }

        // Each segment is a quad from edge to edge.
        Span<ushort> indices = batch.Indices.AsSpan(batch.IndexCount, (count - 1) * IndicesPerSegment);
        for (int segment = 0; segment < count - 1; segment++)
        {
            Quads(indices.Slice(segment * IndicesPerSegment, IndicesPerSegment), first + (segment * Across));
        }

        batch.IndexCount += indices.Length;
        batch.Vertices += count * Across;
        _count++;
    }

    /// <summary>Draws the gathered strips, adding their light, and empties the frame's room.</summary>
    /// <param name="canvas">The destination canvas, in scene coordinates.</param>
    /// <param name="paint">The paint whose blend adds the light.</param>
    internal void Draw(SKCanvas canvas, SKPaint paint)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        ArgumentNullException.ThrowIfNull(paint);
        using SKPaint feathered = paint.Clone();
        feathered.Shader = Feather;
        Handed = 0;
        Drawn = _count;
        DrawnPlaces = 0;
        foreach (Batch batch in _batches)
        {
            if (batch.Vertices == 0)
            {
                continue;
            }

            // The indexes a frame before used past this frame's become triangles of no area.
            if (batch.Cleared > batch.IndexCount)
            {
                Array.Clear(batch.Indices, batch.IndexCount, batch.Cleared - batch.IndexCount);
            }

            // The vertices' own colours are the light, feathered across (Modulate); the paint adds it to the frame.
            canvas.DrawVertices(SKVertexMode.Triangles, batch.Positions, batch.Places, batch.Colors, SKBlendMode.Modulate, batch.Indices, feathered);
            Handed += batch.Positions.Length;
            DrawnPlaces += batch.Vertices / Across;
            batch.Cleared = batch.IndexCount;
            batch.Vertices = 0;
            batch.IndexCount = 0;
        }

        _count = 0;
        _batch = 0;
    }

    /// <summary>A segment's quad, edge to edge, from its first place's first vertex.</summary>
    private static void Quads(Span<ushort> into, int v)
    {
        into[5] = (ushort)(v + 2);
        into[0] = (ushort)v;
        into[1] = (ushort)(v + 1);
        into[2] = (ushort)(v + 2);
        into[3] = (ushort)(v + 1);
        into[4] = (ushort)(v + 3);
    }

    /// <summary>The batch with room for a strip of a number of places: the one being filled, or the next.</summary>
    private Batch Room(int places)
    {
        if (_batch < _batches.Count && _batches[_batch].Vertices + (places * Across) > BatchVertices)
        {
            _batch++;
        }

        if (_batch == _batches.Count)
        {
            _batches.Add(new Batch(_indexRoom));
        }

        return _batches[_batch];
    }

    /// <summary>One draw call's strips: their vertices, colours and triangles, and how much of each this frame fills.</summary>
    private sealed class Batch(int indexRoom)
    {
        internal SKPoint[] Positions { get; } = new SKPoint[BatchVertices];

        // Each vertex's place on the feather: every place's first vertex at one edge, its second at the other.
        internal SKPoint[] Places { get; } = [.. Enumerable.Range(0, BatchVertices).Select(v => v % Across == 0 ? Edge : OtherEdge)];

        internal SKColor[] Colors { get; } = new SKColor[BatchVertices];

        internal ushort[] Indices { get; } = new ushort[indexRoom];

        internal int Vertices { get; set; }

        internal int IndexCount { get; set; }

        // How far the indexes reached when last drawn, so the next frame clears only what it leaves behind.
        internal int Cleared { get; set; }
    }
}
