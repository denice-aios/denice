// Copyright (c) Denice.ai. All rights reserved.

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
    private int _count;

    private OrbLines(int capacity, int places)
    {
        _capacity = capacity;
        _places = places;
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
        if (places.Length != _places || halfWidths.Length != _places || lights.Length != _places)
        {
            throw new ArgumentException("A strip has the places the strips were made with.", nameof(places));
        }

        if (_count == _capacity)
        {
            return;
        }

        SKPoint[] positions = _positions[_count / _perBatch];
        SKPoint[] coordinates = _coordinates[_count / _perBatch];
        int at = (_count % _perBatch) * _places * Across;
        float sign = amber ? -1 : 1;
        for (int place = 0; place < _places; place++)
        {
            SKPoint before = places[Math.Max(0, place - 1)];
            SKPoint after = places[Math.Min(_places - 1, place + 1)];
            float dx = after.X - before.X;
            float dy = after.Y - before.Y;
            float length = MathF.Sqrt((dx * dx) + (dy * dy));
            float scale = length > 0 ? halfWidths[place] / length : 0;
            var normal = new SKPoint(-dy * scale, dx * scale);
            float light = sign * (lights[place] + ((place & 1) * Apart));
            int v = at + (place * Across);
            positions[v] = places[place] - normal;
            positions[v + 1] = places[place] + normal;
            coordinates[v] = new SKPoint(light, -1);
            coordinates[v + 1] = new SKPoint(light, 1);
        }

        _count++;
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
}
