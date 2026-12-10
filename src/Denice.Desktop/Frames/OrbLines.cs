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
/// takes a third fewer vertices and half the triangles of a strip with a vertex at its middle. A strip is given place by
/// place (<see cref="Begin"/>, <see cref="Put"/>, <see cref="End"/>), so whoever works its places out builds it in the
/// same pass; each place's two vertices are worked out as soon as the place after it is given. A line is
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

    /// <summary>The vertices one draw call takes: 3,072 places, small enough that a frame's last, part-filled batch wastes little.</summary>
    internal const int BatchVertices = 6144;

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

    // Every segment's quad a batch can hold, one after another: a strip's are the run of them from its first vertex.
    private static readonly ushort[] Segments = [.. Enumerable.Range(0, ((BatchVertices / Across) - 1) * IndicesPerSegment).Select(Segment)];

    // A strip given with no jerk: it is never cut.
    private static readonly OrbSlices Whole = new(null, SKPoint.Empty, 1);

    private readonly List<Batch> _batches = [];
    private readonly int _places;
    private readonly int _capacity;
    private readonly int _indexRoom;
    private readonly SKPoint[] _piece;
    private readonly float[] _pieceWidths;
    private readonly SKColor[] _pieceColors;
    private readonly SKPoint[] _pieceEdges;
    private readonly SKColor[] _pieceEdgeColors;
    private int _count;
    private int _batch;

    // The strip being given: its piece's places so far, the jerk's slices it is cut at, and its last place given (before
    // any shove), with how far across the slices it lies and its slice.
    private int _pieceCount;
    private OrbSlices _slices = Whole;
    private SKPoint _last;
    private float _lastWidth;
    private SKColor _lastColor;
    private double _lastAcross;
    private int _lastSlice;

    private OrbLines(int capacity, int places)
    {
        _capacity = capacity;
        _places = places;
        _piece = new SKPoint[places + 1];
        _pieceWidths = new float[places + 1];
        _pieceColors = new SKColor[places + 1];
        _pieceEdges = new SKPoint[(places + 1) * Across];
        _pieceEdgeColors = new SKColor[(places + 1) * Across];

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
    internal void Add(SKPoint from, SKPoint to, float width, SKColor color) => Add(from, to, width, color, Whole);

    /// <summary>Adds one line broken by a Degraded jerk's slices, as <see cref="Add(ReadOnlySpan{SKPoint}, ReadOnlySpan{float}, ReadOnlySpan{SKColor}, in OrbSlices)"/>.</summary>
    /// <param name="from">The line's start, in scene coordinates, before any shove.</param>
    /// <param name="to">The line's end, before any shove.</param>
    /// <param name="width">The line's width, in scene coordinates.</param>
    /// <param name="color">The line's colour and light along its middle.</param>
    /// <param name="slices">The jerk's slices.</param>
    internal void Add(SKPoint from, SKPoint to, float width, SKColor color, in OrbSlices slices)
    {
        Begin(slices);
        Put(from, width, color);
        Put(to, width, color);
        End();
    }

    /// <summary>
    /// Adds one strip through its places broken by a Degraded jerk's slices: while the orb is torn, the strip is cut
    /// where it crosses from one slice to another whose shove differs, and each piece is moved by its own slice's shove, so a
    /// line breaks as the orb's slices are shoved apart; once Degraded has come out there is no jerk and it is whole.
    /// With no jerk, or none shoving, the strip is added whole.
    /// </summary>
    /// <param name="places">The strip's places, in scene coordinates, before any shove.</param>
    /// <param name="halfWidths">The strip's half-width at each place.</param>
    /// <param name="colors">The strip's colour and light at each place.</param>
    /// <param name="slices">The jerk's slices.</param>
    internal void Add(ReadOnlySpan<SKPoint> places, ReadOnlySpan<float> halfWidths, ReadOnlySpan<SKColor> colors, in OrbSlices slices)
    {
        if (!slices.Cutting || places.Length < 2)
        {
            Add(places, halfWidths, colors);
            return;
        }

        Begin(slices);
        for (int at = 0; at < places.Length; at++)
        {
            Put(places[at], halfWidths[at], colors[at]);
        }

        End();
    }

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

        Begin(Whole);
        for (int place = 0; place < count; place++)
        {
            Put(places[place], halfWidths[place], colors[place]);
        }

        End();
    }

    /// <summary>
    /// Begins a strip, given place by place (<see cref="Put"/>) and ended (<see cref="End"/>): broken by a Degraded jerk's
    /// slices, as <see cref="Add(ReadOnlySpan{SKPoint}, ReadOnlySpan{float}, ReadOnlySpan{SKColor}, in OrbSlices)"/>.
    /// </summary>
    /// <param name="slices">The jerk's slices.</param>
    internal void Begin(in OrbSlices slices)
    {
        _slices = slices;
        _pieceCount = 0;
    }

    /// <summary>Gives the strip begun its next place: at most as many as the strips were made with.</summary>
    /// <param name="place">The place, in scene coordinates, before any shove.</param>
    /// <param name="halfWidth">The strip's half-width there.</param>
    /// <param name="color">The strip's colour and light along its middle there.</param>
    internal void Put(SKPoint place, float halfWidth, SKColor color)
    {
        if (!_slices.Cutting)
        {
            Append(place, halfWidth, color);
            return;
        }

        double across = _slices.Across(place);
        int to = (int)Math.Floor(across);
        if (_pieceCount > 0)
        {
            Cut(place, halfWidth, color, across, to);
        }

        _last = place;
        _lastWidth = halfWidth;
        _lastColor = color;
        _lastAcross = across;
        _lastSlice = to;
        Append(_slices.Shoved(place, to), halfWidth, color);
    }

    /// <summary>Ends the strip begun, adding its last piece unless the frame's room is full; one place adds nothing.</summary>
    internal void End() => AddPiece();

    /// <summary>Gets the strips gathered since the last draw, for checks: each batch's vertices, their colours and its triangles.</summary>
    /// <returns>The batches being filled, in order.</returns>
    internal Gathering[] Gathered() =>
        [.. _batches.Take(_count > 0 ? _batch + 1 : 0).Select(batch => new Gathering(batch.Positions[..batch.Vertices], batch.Colors[..batch.Vertices], batch.Indices[..batch.IndexCount]))];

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

    /// <summary>The colour a share of the way from one colour to another.</summary>
    private static SKColor Mix(SKColor from, SKColor to, float t) => new(
        (byte)(from.Red + ((to.Red - from.Red) * t)),
        (byte)(from.Green + ((to.Green - from.Green) * t)),
        (byte)(from.Blue + ((to.Blue - from.Blue) * t)),
        (byte)(from.Alpha + ((to.Alpha - from.Alpha) * t)));

    // The index of a segment's quad, edge to edge, from its first place's first vertex: the at-th of all a batch can hold.
    private static ushort Segment(int at)
    {
        int v = at / IndicesPerSegment * Across;
        return (ushort)(v + (at % IndicesPerSegment) switch { 0 => 0, 1 or 3 => 1, 2 or 5 => 2, _ => 3 });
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

    /// <summary>
    /// Cuts the strip where it crosses, from its last place to this one, from one slice to another whose shove differs: the
    /// piece ends on the edge between them, and the next piece starts on it.
    /// </summary>
    private void Cut(SKPoint place, float halfWidth, SKColor color, double across, int to)
    {
        int slice = _lastSlice;
        while (slice != to)
        {
            int step = to > slice ? 1 : -1;
            if (_slices.Shove(slice) != _slices.Shove(slice + step))
            {
                float t = (float)(((step > 0 ? slice + 1 : slice) - _lastAcross) / (across - _lastAcross));
                SKPoint edge = _last + new SKPoint((place.X - _last.X) * t, (place.Y - _last.Y) * t);
                float width = _lastWidth + ((halfWidth - _lastWidth) * t);
                SKColor mixed = Mix(_lastColor, color, t);
                Append(_slices.Shoved(edge, slice), width, mixed);
                AddPiece();
                _pieceCount = 0;
                Append(_slices.Shoved(edge, slice + step), width, mixed);
            }

            slice += step;
        }
    }

    /// <summary>Puts a place into the piece being gathered, and works out the vertices of the place before it.</summary>
    private void Append(SKPoint place, float halfWidth, SKColor color)
    {
        int at = _pieceCount;
        _piece[at] = place;
        _pieceWidths[at] = halfWidth;
        _pieceColors[at] = color;
        _pieceCount = at + 1;
        if (at > 0)
        {
            Widen(at - 1, Math.Max(0, at - 2), at);
        }
    }

    /// <summary>
    /// Works out a place's two vertices: widened across the strip's way there (the way from the place before to the place
    /// after); where the way has no length, the strip has no width.
    /// </summary>
    private void Widen(int place, int before, int after)
    {
        float dx = _piece[after].X - _piece[before].X;
        float dy = _piece[after].Y - _piece[before].Y;
        float length = MathF.Sqrt((dx * dx) + (dy * dy));
        float scale = length > 0 ? _pieceWidths[place] / length : 0;
        var normal = new SKPoint(-dy * scale, dx * scale);
        int v = place * Across;
        _pieceEdges[v] = _piece[place] - normal;
        _pieceEdges[v + 1] = _piece[place] + normal;
        _pieceEdgeColors[v] = _pieceColors[place];
        _pieceEdgeColors[v + 1] = _pieceColors[place];
    }

    /// <summary>Adds the gathered piece as a strip, when it has a length, unless the frame's room is full.</summary>
    private void AddPiece()
    {
        int count = _pieceCount;
        if (count < 2 || _count == _capacity)
        {
            return;
        }

        Widen(count - 1, count - 2, count - 1);
        Batch batch = Room(count);
        int first = batch.Vertices;
        int vertices = count * Across;
        int indices = (count - 1) * IndicesPerSegment;
        _pieceEdges.AsSpan(0, vertices).CopyTo(batch.Positions.AsSpan(first));
        _pieceEdgeColors.AsSpan(0, vertices).CopyTo(batch.Colors.AsSpan(first));
        Segments.AsSpan(first / Across * IndicesPerSegment, indices).CopyTo(batch.Indices.AsSpan(batch.IndexCount));
        batch.IndexCount += indices;
        batch.Vertices += vertices;
        _count++;
    }

    /// <summary>One batch's strips as gathered, for checks.</summary>
    /// <param name="Positions">Its vertices.</param>
    /// <param name="Colors">Their colours.</param>
    /// <param name="Indices">Its triangles' vertices.</param>
    internal sealed record Gathering(SKPoint[] Positions, SKColor[] Colors, ushort[] Indices);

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
