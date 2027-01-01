// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using System.Numerics;
using System.Text.Json;
using SkiaSharp;

namespace Denice.Desktop.Frames;

/// <summary>
/// The base of an object (<see cref="ShapeKind"/>): a point, a path or a 2D outline, in its own units, y up. A path or an
/// outline owns its curves, Skia's path, made once in its constructor and released in its Dispose: a face is drawn whole
/// from it (<see cref="DrawCurves"/>), curves and holes and all, with nothing made per frame. Whoever makes a base owns it.
/// It is also kept as its rings: each
/// of its contours flattened to points and thinned, as the fog's ribbons are, to its corners and the ends of its straight
/// runs (<see cref="OrbRibbonPlaces"/>), so no point is drawn that does not show. A string's points are moved each frame,
/// so it keeps only how many it has. Bases are data (<see cref="FromData"/>): a new shape is a new entry, never new code.
/// </summary>
internal sealed class ShapeBase : IDisposable
{
    /// <summary>How far a base's rings may pass from its curves, as a share of its size.</summary>
    internal const float Flatness = 0.002f;

    // The points a curve is sampled at before thinning: about this many along a contour as long as the base is wide.
    private const int Samples = 160;

    // The curves; null for a point or a string.
    private readonly SKPath? _curves;

    // A point or a string: no curves.
    private ShapeBase(ShapeKind kind, Vector2[][] rings, int stringPoints)
    {
        Kind = kind;
        Rings = rings;
        StringPoints = stringPoints;
        Surface = ShapeSurface.Plane;
    }

    // A path or an outline: its curves made from their tracing, and its rings flattened from them.
    private ShapeBase(ShapeKind kind, Action<SKPathBuilder> trace, SKPathFillType fill, ShapeSurface surface)
    {
        Kind = kind;
        Surface = surface;
        SKPath curves = Path(trace, fill);
        Vector2[][] rings = Flatten(curves, out bool closed);
        if (rings.Length == 0)
        {
            curves.Dispose();
            throw new InvalidDataException("A shape's curves have no contour.");
        }

        _curves = curves;
        Rings = rings;
        Closed = closed;
    }

    /// <summary>Gets the kind.</summary>
    internal ShapeKind Kind { get; }

    /// <summary>Gets the points of the base's curves, which a face hands to Skia each time it is drawn; 0 for a point or a string.</summary>
    internal int CurvePoints => _curves?.PointCount ?? 0;

    /// <summary>
    /// Gets the base's curves, or <see langword="null"/> for a point or a string. The base owns them: a caller uses them only
    /// inside a method, as a figure's points are spread over a shape's outline (<see cref="OrbOutlines"/>), and keeps none.
    /// </summary>
    internal SKPath? Curves => _curves;

    /// <summary>Gets each contour flattened and thinned: the points it is drawn through.</summary>
    internal IReadOnlyList<Vector2[]> Rings { get; }

    /// <summary>Gets a value indicating whether the contours are closed: a 2D outline.</summary>
    internal bool Closed { get; }

    /// <summary>Gets a string's points; 0 for every other kind.</summary>
    internal int StringPoints { get; }

    /// <summary>Gets where the base lies: its own plane, or wrapped onto a sphere.</summary>
    internal ShapeSurface Surface { get; }

    /// <summary>Gets the base's dimension: 0 for a point, 1 for a path, 2 for an outline.</summary>
    internal int Dimension => Kind switch
    {
        ShapeKind.Point => 0,
        ShapeKind.Line or ShapeKind.Curve or ShapeKind.String => 1,
        _ => 2,
    };

    /// <inheritdoc />
    public void Dispose() => _curves?.Dispose();

    /// <summary>Gets a point.</summary>
    /// <returns>The base.</returns>
    internal static ShapeBase Point() => new(ShapeKind.Point, [[Vector2.Zero]], 0);

    /// <summary>Gets a straight path through points.</summary>
    /// <param name="points">The points, at least 2.</param>
    /// <returns>The base.</returns>
    internal static ShapeBase Line(params Vector2[] points) => Line(points, ShapeSurface.Plane);

    /// <summary>Gets a straight path through points, where it lies.</summary>
    /// <param name="points">The points, at least 2.</param>
    /// <param name="surface">Where it lies.</param>
    /// <returns>The base.</returns>
    internal static ShapeBase Line(Vector2[] points, ShapeSurface surface) => new(ShapeKind.Line, Polyline(points, close: false), SKPathFillType.Winding, surface);

    /// <summary>Gets a curved path with handles.</summary>
    /// <param name="svg">Its SVG path data.</param>
    /// <returns>The base.</returns>
    internal static ShapeBase Curve(string svg) => new(ShapeKind.Curve, Parse(svg, SKMatrix.Identity), SKPathFillType.Winding, ShapeSurface.Plane);

    /// <summary>Gets a path able to move: its points are given each frame.</summary>
    /// <param name="points">How many points it moves through, at least 2.</param>
    /// <returns>The base.</returns>
    internal static ShapeBase String(int points)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(points, 2);
        return new ShapeBase(ShapeKind.String, [], points);
    }

    /// <summary>Gets a circle.</summary>
    /// <param name="radius">Its radius.</param>
    /// <returns>The base.</returns>
    internal static ShapeBase Circle(float radius) =>
        new(ShapeKind.Circle, path => path.AddCircle(0, 0, radius, SKPathDirection.Clockwise), SKPathFillType.Winding, ShapeSurface.Plane);

    /// <summary>Gets a rectangle about the centre.</summary>
    /// <param name="width">Its width.</param>
    /// <param name="height">Its height.</param>
    /// <returns>The base.</returns>
    internal static ShapeBase Rectangle(float width, float height) =>
        new(ShapeKind.Rectangle, path => path.AddRect(SKRect.Create(-width / 2, -height / 2, width, height), SKPathDirection.Clockwise), SKPathFillType.Winding, ShapeSurface.Plane);

    /// <summary>Gets a polygon through its corners.</summary>
    /// <param name="corners">The corners, at least 3.</param>
    /// <param name="surface">Where it lies.</param>
    /// <returns>The base.</returns>
    internal static ShapeBase Polygon(Vector2[] corners, ShapeSurface surface = ShapeSurface.Plane) => new(ShapeKind.Polygon, Polyline(corners, close: true), SKPathFillType.Winding, surface);

    /// <summary>Gets closed curves with handles.</summary>
    /// <param name="svg">Their SVG path data.</param>
    /// <param name="units">The transform from the data's units to the base's, y up.</param>
    /// <returns>The base.</returns>
    internal static ShapeBase CurveOutline(string svg, SKMatrix units) => new(ShapeKind.CurveOutline, Parse(svg, units), SKPathFillType.Winding, ShapeSurface.Plane);

    /// <summary>Gets a symbol's art: closed curves, holes by the even-odd rule.</summary>
    /// <param name="svg">Its SVG path data.</param>
    /// <param name="units">The transform from the data's units to the base's, y up.</param>
    /// <returns>The base.</returns>
    internal static ShapeBase Symbol(string svg, SKMatrix units) => new(ShapeKind.Symbol, Parse(svg, units), SKPathFillType.EvenOdd, ShapeSurface.Plane);

    /// <summary>Gets a symbol's art from curves: closed curves, holes by the even-odd rule, traced into the base's own.</summary>
    /// <param name="path">The curves, in the base's units, y up, with no curve crossing another; the caller keeps and releases them.</param>
    /// <returns>The base.</returns>
    internal static ShapeBase Symbol(SKPath path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return new(ShapeKind.Symbol, Traced(path), SKPathFillType.EvenOdd, ShapeSurface.Plane);
    }

    /// <summary>
    /// Reads a base from its data: <c>{"kind": "circle", "radius": 1}</c>, <c>{"kind": "rectangle", "width": 2, "height": 1}</c>,
    /// <c>{"kind": "polygon", "points": [x, y, ...]}</c>, <c>{"kind": "line", "points": [...]}</c>,
    /// <c>{"kind": "curve" | "curveOutline" | "symbol", "svg": "M..."}</c>, <c>{"kind": "string", "count": 12}</c> or
    /// <c>{"kind": "point"}</c>.
    /// </summary>
    /// <param name="data">The base's JSON object.</param>
    /// <param name="units">The transform from the data's units to the base's, for SVG data.</param>
    /// <returns>The base.</returns>
    /// <exception cref="InvalidDataException">The data names no kind, an unknown one, or lacks what its kind needs.</exception>
    internal static ShapeBase FromData(JsonElement data, SKMatrix units)
    {
        try
        {
            string kind = data.GetProperty("kind").GetString() ?? string.Empty;
            return kind switch
            {
                "point" => Point(),
                "line" => Line(Points(data)),
                "curve" => Curve(Svg(data)),
                "string" => String(data.GetProperty("count").GetInt32()),
                "circle" => Circle(data.GetProperty("radius").GetSingle()),
                "rectangle" => Rectangle(data.GetProperty("width").GetSingle(), data.GetProperty("height").GetSingle()),
                "polygon" => Polygon(Points(data)),
                "curveOutline" => CurveOutline(Svg(data), units),
                "symbol" => Symbol(Svg(data), units),
                _ => throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"No shape is of the kind {kind}.")),
            };
        }
        catch (Exception exception) when (exception is KeyNotFoundException or InvalidOperationException or FormatException or ArgumentException)
        {
            throw new InvalidDataException("A shape's data lacks what its kind needs.", exception);
        }
    }

    /// <summary>Draws the base's curves whole with a paint, in the canvas's current transform.</summary>
    /// <param name="canvas">The canvas.</param>
    /// <param name="paint">The paint.</param>
    /// <exception cref="InvalidOperationException">The base is a point or a string, which has no curves.</exception>
    internal void DrawCurves(SKCanvas canvas, SKPaint paint)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        canvas.DrawPath(_curves ?? throw new InvalidOperationException($"A {Kind} base has no curves."), paint);
    }

    /// <summary>Makes a path from a tracing, with its fill rule; the caller releases it.</summary>
    private static SKPath Path(Action<SKPathBuilder> trace, SKPathFillType fill)
    {
        using var builder = new SKPathBuilder { FillType = fill };
        trace(builder);
        return builder.Detach();
    }

    private static string Svg(JsonElement data) => data.GetProperty("svg").GetString() ?? throw new InvalidDataException("A shape's SVG data is empty.");

    private static Vector2[] Points(JsonElement data)
    {
        float[] values = [.. data.GetProperty("points").EnumerateArray().Select(value => value.GetSingle())];
        return [.. Enumerable.Range(0, values.Length / 2).Select(at => new Vector2(values[at * 2], values[(at * 2) + 1]))];
    }

    /// <summary>Parses SVG path data into the base's units and returns its tracing (<see cref="Traced"/>).</summary>
    private static Action<SKPathBuilder> Parse(string svg, SKMatrix units)
    {
        using SKPath path = SKPath.ParseSvgPathData(svg) ?? throw new InvalidDataException("A shape's SVG path data does not parse.");
        path.Transform(units);
        return Traced(path);
    }

    /// <summary>
    /// Reads a path into its verbs, points and conic weights, and returns their tracing: the same path traced segment by
    /// segment into the base's own. The path stays its caller's.
    /// </summary>
    private static Action<SKPathBuilder> Traced(SKPath path)
    {
        var verbs = new List<SKPathVerb>();
        var points = new List<SKPoint>();
        var weights = new List<float>();
        using SKPath.RawIterator segments = path.CreateRawIterator();
        Span<SKPoint> segment = stackalloc SKPoint[4];
        for (SKPathVerb verb = segments.Next(segment); verb != SKPathVerb.Done; verb = segments.Next(segment))
        {
            verbs.Add(verb);

            // A move's point is its first; every other segment's first point is where the one before it ended.
            int first = verb == SKPathVerb.Move ? 0 : 1;
            int count = verb switch
            {
                SKPathVerb.Move or SKPathVerb.Line => 1,
                SKPathVerb.Quad or SKPathVerb.Conic => 2,
                SKPathVerb.Cubic => 3,
                _ => 0,
            };
            for (int at = first; at < first + count; at++)
            {
                points.Add(segment[at]);
            }

            if (verb == SKPathVerb.Conic)
            {
                weights.Add(segments.ConicWeight());
            }
        }

        SKPathVerb[] kept = [.. verbs];
        SKPoint[] placed = [.. points];
        float[] weighed = [.. weights];
        return builder => Trace(builder, kept, placed, weighed);
    }

    /// <summary>Traces segments read from a path into a builder: each verb with its own points, and each conic with its weight.</summary>
    private static void Trace(SKPathBuilder builder, SKPathVerb[] verbs, SKPoint[] points, float[] weights)
    {
        int point = 0;
        int weight = 0;
        foreach (SKPathVerb verb in verbs)
        {
            switch (verb)
            {
                case SKPathVerb.Move:
                    builder.MoveTo(points[point++]);
                    break;
                case SKPathVerb.Line:
                    builder.LineTo(points[point++]);
                    break;
                case SKPathVerb.Quad:
                    builder.QuadTo(points[point], points[point + 1]);
                    point += 2;
                    break;
                case SKPathVerb.Conic:
                    builder.ConicTo(points[point], points[point + 1], weights[weight++]);
                    point += 2;
                    break;
                case SKPathVerb.Cubic:
                    builder.CubicTo(points[point], points[point + 1], points[point + 2]);
                    point += 3;
                    break;
                default:
                    builder.Close();
                    break;
            }
        }
    }

    private static Action<SKPathBuilder> Polyline(Vector2[] points, bool close)
    {
        if (points.Length < (close ? 3 : 2))
        {
            throw new InvalidDataException("A shape has too few points for its kind.");
        }

        SKPoint[] corners = [.. points.Select(point => new SKPoint(point.X, point.Y))];
        return path => path.AddPoly(corners, close);
    }

    /// <summary>
    /// Each contour of the curves flattened, sampled finely along its length, then thinned to its corners and the ends of
    /// its straight runs, within <see cref="Flatness"/> of the base's size; a closed contour does not repeat its first point.
    /// </summary>
    private static Vector2[][] Flatten(SKPath curves, out bool closed)
    {
        float size = Math.Max(curves.Bounds.Width, curves.Bounds.Height);
        float tolerance = Math.Max(1e-6f, size * Flatness);
        var rings = new List<Vector2[]>();
        closed = false;
        using var measure = new SKPathMeasure(curves, false);
        do
        {
            float length = measure.Length;
            if (!(length > 0))
            {
                continue;
            }

            closed |= measure.IsClosed;
            int count = Math.Max(2, (int)Math.Ceiling(Samples * length / Math.Max(size, 1e-6f)));
            var points = new Vector3[count + 1];
            for (int at = 0; at <= count; at++)
            {
                SKPoint point = measure.GetPosition(length * at / count);
                points[at] = new Vector3(point.X, point.Y, 0);
            }

            var kept = new int[points.Length];
            int kepts = OrbRibbonPlaces.Keep(points, new float[points.Length], tolerance, kept);
            int ring = measure.IsClosed ? kepts - 1 : kepts;
            rings.Add([.. kept.Take(ring).Select(at => new Vector2(points[at].X, points[at].Y))]);
        }
        while (measure.NextContour());

        return [.. rings];
    }
}
