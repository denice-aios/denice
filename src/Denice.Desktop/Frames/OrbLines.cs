// Copyright (c) Denice.ai. All rights reserved.

using System.Numerics;
using SkiaSharp;

namespace Denice.Desktop.Frames;

/// <summary>
/// The orb's lines (the crust's links) and its ribbons (the fog's trails of light), gathered each frame and drawn in a few
/// batched calls instead of one call each. Each is a feathered strip through its places: full light along its middle and
/// none at its edges, its half-width out on each side, so a line carries the light of an antialiased line of that width
/// and a ribbon's light falls off softly across it (Skia's own strokes cannot change width along their length). A line is
/// a strip of two places; a ribbon's places each have their own width and light, so it can taper and fade. The GPU lights
/// them: each place hands Skia only its two edges, and each edge's texture coordinates carry the place's light (negative
/// for a strip that turns amber under Degraded, <see cref="OrbAmber"/>) and its side, -1 or 1; a shader on the GPU
/// (<see cref="Shader"/>) feathers the light across the strip and gives it its colour. The strips add their light as the
/// orb's lines do. A batch holds as many strips as one call's 16-bit indexes reach; its arrays are kept from frame to
/// frame, and the room a frame leaves empty holds strips of no area, which draw nothing.
/// </summary>
internal sealed class OrbLines
{
    /// <summary>The lines (strips of two places) one draw call takes.</summary>
    internal const int BatchLines = BatchVertices / (2 * Across);

    /// <summary>
    /// The light added to every other place's, so two places of a strip never carry the same coordinates: a CPU canvas maps
    /// each triangle's coordinates to its corners and draws none for a triangle whose coordinates have no area. Far under
    /// one step of a drawn light.
    /// </summary>
    internal const float Apart = 1f / 2048;

    private const int BatchVertices = 60000;
    private const int Across = 2;
    private const int IndicesPerSegment = 6;

    // The strip's light and colour from its coordinates: the light (its sign the amber turn) and its side, feathered across.
    private const string Source = """
        layout(color) uniform half4 colour;
        layout(color) uniform half4 amber;
        uniform half amberShare;
        uniform half brighter;

        half4 main(float2 at) {
            half turn = at.x < 0 ? amberShare : 0;
            half light = half(clamp(abs(at.x) * (1 + (brighter * turn)), 0, 1)) * half(1 - abs(at.y));
            return half4(mix(colour.rgb, amber.rgb, turn) * light, light);
        }
        """;

    private static readonly ushort[] LineIndices = Indices(2, BatchLines);
    private static readonly Lazy<SKRuntimeEffect> Effect = new(() => OrbShaders.Compile(Source));
    private readonly SKPoint[][] _positions;
    private readonly SKPoint[][] _coordinates;
    private readonly ushort[] _indices;
    private readonly int _places;
    private readonly int _perBatch;
    private readonly int _capacity;
    private readonly float[] _normalX;
    private readonly float[] _normalY;
    private int _count;

    private OrbLines(int capacity, int places)
    {
        _capacity = capacity;
        _places = places;
        _normalX = new float[(capacity * places) + Vector<float>.Count];
        _normalY = new float[(capacity * places) + Vector<float>.Count];
        _perBatch = BatchVertices / (places * Across);
        _indices = places == 2 ? LineIndices : Indices(places, _perBatch);
        int batches = (capacity + _perBatch - 1) / _perBatch;
        _positions = new SKPoint[batches][];
        _coordinates = new SKPoint[batches][];
        for (int batch = 0; batch < batches; batch++)
        {
            _positions[batch] = new SKPoint[_perBatch * places * Across];
            _coordinates[batch] = new SKPoint[_perBatch * places * Across];
        }
    }

    /// <summary>Gets the strips gathered since the last draw.</summary>
    internal int Count => _count;

    /// <summary>Gets the strips one draw call takes.</summary>
    internal int PerBatch => _perBatch;

    /// <summary>Gets the vertices the gathered strips hand to Skia.</summary>
    internal int Vertices => _count * _places * Across;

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
    /// <param name="light">The line's light along its middle, 0..1.</param>
    /// <param name="amber">Whether the line is one that turns amber under Degraded.</param>
    internal void Add(SKPoint from, SKPoint to, float width, float light, bool amber) => Add([from, to], [width, width], [light, light], amber);

    /// <summary>
    /// Adds one strip through its places, unless the frame's room is full. Each place is widened across the strip's way
    /// there (the way from the place before to the place after); where the way has no length, the strip has no width.
    /// </summary>
    /// <param name="places">The strip's places, in scene coordinates, as many as the strips were made with.</param>
    /// <param name="halfWidths">The strip's half-width at each place, in scene coordinates.</param>
    /// <param name="lights">The strip's light along its middle at each place, 0..1.</param>
    /// <param name="amber">Whether the strip is one that turns amber under Degraded.</param>
    internal void Add(ReadOnlySpan<SKPoint> places, ReadOnlySpan<float> halfWidths, ReadOnlySpan<float> lights, bool amber)
    {
        Span<float> xs = stackalloc float[places.Length];
        Span<float> ys = stackalloc float[places.Length];
        for (int place = 0; place < places.Length; place++)
        {
            xs[place] = places[place].X;
            ys[place] = places[place].Y;
        }

        Add(xs, ys, halfWidths, lights, [amber]);
    }

    /// <summary>
    /// Adds strips through their places given as x and y, place after place and strip after strip, as
    /// <see cref="Add(ReadOnlySpan{SKPoint}, ReadOnlySpan{float}, ReadOnlySpan{float}, bool)"/> adds each, until the frame's
    /// room is full. Each place's way across is worked out for many places at once (<see cref="Vector{T}"/>).
    /// </summary>
    /// <param name="xs">The strips' places' x, in scene coordinates: the strips made with this many places each.</param>
    /// <param name="ys">The strips' places' y.</param>
    /// <param name="halfWidths">The strips' half-width at each place, in scene coordinates.</param>
    /// <param name="lights">The strips' light along their middle at each place, 0..1.</param>
    /// <param name="amber">Whether each strip is one that turns amber under Degraded.</param>
    internal void Add(ReadOnlySpan<float> xs, ReadOnlySpan<float> ys, ReadOnlySpan<float> halfWidths, ReadOnlySpan<float> lights, ReadOnlySpan<bool> amber)
    {
        int strips = amber.Length;
        if (xs.Length < strips * _places || ys.Length < xs.Length || halfWidths.Length < xs.Length || lights.Length < xs.Length || xs.Length % _places != 0)
        {
            throw new ArgumentException("A strip has the places the strips were made with.", nameof(xs));
        }

        strips = Math.Min(strips, _capacity - _count);
        Normals(xs, ys, halfWidths, strips * _places);
        for (int strip = 0; strip < strips; strip++, _count++)
        {
            SKPoint[] positions = _positions[_count / _perBatch];
            SKPoint[] coordinates = _coordinates[_count / _perBatch];
            int v = (_count % _perBatch) * _places * Across;
            float sign = amber[strip] ? -1 : 1;
            for (int place = 0, at = strip * _places; place < _places; place++, at++, v += Across)
            {
                float light = sign * (lights[at] + ((place & 1) * Apart));
                positions[v] = new SKPoint(xs[at] - _normalX[at], ys[at] - _normalY[at]);
                positions[v + 1] = new SKPoint(xs[at] + _normalX[at], ys[at] + _normalY[at]);
                coordinates[v] = new SKPoint(light, -1);
                coordinates[v + 1] = new SKPoint(light, 1);
            }
        }
    }

    /// <summary>Draws the gathered strips, adding their light in their colour, and empties the frame's room.</summary>
    /// <param name="canvas">The destination canvas, in scene coordinates.</param>
    /// <param name="colour">The strips' colour.</param>
    /// <param name="amber">How far Degraded has turned the strips that turn amber, 0..1.</param>
    internal void Draw(SKCanvas canvas, SKColor colour, double amber)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        if (_count == 0)
        {
            return;
        }

        using SKShader shader = Shader(colour, amber);
        using var paint = new SKPaint { BlendMode = SKBlendMode.Plus, Shader = shader };
        int vertices = _places * Across;
        for (int batch = 0; batch * _perBatch < _count; batch++)
        {
            int strips = Math.Min(_perBatch, _count - (batch * _perBatch));
            Array.Clear(_positions[batch], strips * vertices, (_perBatch - strips) * vertices);
            canvas.DrawVertices(SKVertexMode.Triangles, _positions[batch], _coordinates[batch], null, _indices, paint);
        }

        _count = 0;
    }

    /// <summary>The strips' shader: their light feathered across them, in their colour, or toward amber as far as Degraded has come in.</summary>
    private static SKShader Shader(SKColor colour, double amber)
    {
        using var uniforms = new SKRuntimeEffectUniforms(Effect.Value)
        {
            ["colour"] = colour,
            ["amber"] = OrbAmber.Amber,
            ["amberShare"] = (float)Math.Clamp(amber, 0, 1),
            ["brighter"] = (float)OrbAmber.Brighter,
        };
        return Effect.Value.ToShader(uniforms);
    }

    /// <summary>One batch's triangles: each segment of a strip is one quad, edge to edge.</summary>
    private static ushort[] Indices(int places, int strips)
    {
        int segments = places - 1;
        var indices = new ushort[strips * segments * IndicesPerSegment];
        ReadOnlySpan<int> quad = [0, 1, 2, 1, 3, 2];
        int at = 0;
        for (int strip = 0; strip < strips; strip++)
        {
            for (int segment = 0; segment < segments; segment++)
            {
                int v = ((strip * places) + segment) * Across;
                for (int corner = 0; corner < IndicesPerSegment; corner++)
                {
                    indices[at++] = (ushort)(v + quad[corner]);
                }
            }
        }

        return indices;
    }

    /// <summary>
    /// Each place's way across its strip, half its width long: square to the way from the place before to the place after
    /// (a strip's end uses itself), none where that way has no length.
    /// </summary>
    private void Normals(ReadOnlySpan<float> xs, ReadOnlySpan<float> ys, ReadOnlySpan<float> halfWidths, int places)
    {
        int width = Vector<float>.Count;
        int at = 1;
        for (; at + width + 1 <= places; at += width)
        {
            Vector<float> dx = new Vector<float>(xs[(at + 1)..]) - new Vector<float>(xs[(at - 1)..]);
            Vector<float> dy = new Vector<float>(ys[(at + 1)..]) - new Vector<float>(ys[(at - 1)..]);
            Vector<float> length = Vector.SquareRoot((dx * dx) + (dy * dy));
            Vector<float> scale = Vector.ConditionalSelect(Vector.GreaterThan(length, Vector<float>.Zero), new Vector<float>(halfWidths[at..]) / length, Vector<float>.Zero);
            (-dy * scale).CopyTo(_normalX, at);
            (dx * scale).CopyTo(_normalY, at);
        }

        for (; at < places; at++)
        {
            Normal(xs, ys, halfWidths, at, at - 1, Math.Min(places - 1, at + 1));
        }

        // Each strip's ends use themselves for the place beyond.
        for (int first = 0; first < places; first += _places)
        {
            Normal(xs, ys, halfWidths, first, first, first + 1);
            Normal(xs, ys, halfWidths, first + _places - 1, first + _places - 2, first + _places - 1);
        }
    }

    private void Normal(ReadOnlySpan<float> xs, ReadOnlySpan<float> ys, ReadOnlySpan<float> halfWidths, int at, int before, int after)
    {
        float dx = xs[after] - xs[before];
        float dy = ys[after] - ys[before];
        float length = MathF.Sqrt((dx * dx) + (dy * dy));
        float scale = length > 0 ? halfWidths[at] / length : 0;
        _normalX[at] = -dy * scale;
        _normalY[at] = dx * scale;
    }
}
