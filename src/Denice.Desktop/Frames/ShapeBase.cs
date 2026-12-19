// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using System.Numerics;
using System.Text.Json;
using SkiaSharp;

namespace Denice.Desktop.Frames;

/// <summary>
/// The base of an object (<see cref="ShapeKind"/>): a point, a path or a 2D outline, in its own units, y up. A path or an
/// outline is kept as its curves (Skia's path, which draws a face whole, curves and holes and all) and as its rings: each
/// of its contours flattened to points and thinned, as the fog's ribbons are, to its corners and the ends of its straight
/// runs (<see cref="OrbRibbonPlaces"/>), so no point is drawn that does not show. A string's points are moved each frame,
/// so it keeps only how many it has. Bases are data (<see cref="FromData"/>): a new shape is a new entry, never new code.
/// </summary>
internal sealed class ShapeBase
{
    /// <summary>How far a base's rings may pass from its curves, as a share of its size.</summary>
    internal const float Flatness = 0.002f;

    // The points a curve is sampled at before thinning: about this many along a contour as long as the base is wide.
    private const int Samples = 160;

    private ShapeBase(ShapeKind kind, SKPath? curves, Vector2[][] rings, bool closed, int stringPoints, ShapeSurface surface)
    {
        Kind = kind;
        Curves = curves;
        Rings = rings;
        Closed = closed;
        StringPoints = stringPoints;
        Surface = surface;
    }

    /// <summary>Gets the kind.</summary>
    internal ShapeKind Kind { get; }

    /// <summary>Gets the base's curves, or <see langword="null"/> for a point or a string.</summary>
    internal SKPath? Curves { get; }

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

    /// <summary>Gets a point.</summary>
    /// <returns>The base.</returns>
    internal static ShapeBase Point() => new(ShapeKind.Point, null, [[Vector2.Zero]], false, 0, ShapeSurface.Plane);

    /// <summary>Gets a straight path through points.</summary>
    /// <param name="points">The points, at least 2.</param>
    /// <returns>The base.</returns>
    internal static ShapeBase Line(params Vector2[] points) => Line(points, ShapeSurface.Plane);

    /// <summary>Gets a straight path through points, where it lies.</summary>
    /// <param name="points">The points, at least 2.</param>
    /// <param name="surface">Where it lies.</param>
    /// <returns>The base.</returns>
    internal static ShapeBase Line(Vector2[] points, ShapeSurface surface) => Of(ShapeKind.Line, Polyline(points, close: false), surface);

    /// <summary>Gets a curved path with handles.</summary>
    /// <param name="svg">Its SVG path data.</param>
    /// <returns>The base.</returns>
    internal static ShapeBase Curve(string svg) => Of(ShapeKind.Curve, Parse(svg), ShapeSurface.Plane);

    /// <summary>Gets a path able to move: its points are given each frame.</summary>
    /// <param name="points">How many points it moves through, at least 2.</param>
    /// <returns>The base.</returns>
    internal static ShapeBase String(int points)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(points, 2);
        return new ShapeBase(ShapeKind.String, null, [], false, points, ShapeSurface.Plane);
    }

    /// <summary>Gets a circle.</summary>
    /// <param name="radius">Its radius.</param>
    /// <returns>The base.</returns>
    internal static ShapeBase Circle(float radius)
    {
        using var path = new SKPathBuilder();
        path.AddCircle(0, 0, radius, SKPathDirection.Clockwise);
        return Of(ShapeKind.Circle, path.Detach(), ShapeSurface.Plane);
    }

    /// <summary>Gets a rectangle about the centre.</summary>
    /// <param name="width">Its width.</param>
    /// <param name="height">Its height.</param>
    /// <returns>The base.</returns>
    internal static ShapeBase Rectangle(float width, float height)
    {
        using var path = new SKPathBuilder();
        path.AddRect(SKRect.Create(-width / 2, -height / 2, width, height), SKPathDirection.Clockwise);
        return Of(ShapeKind.Rectangle, path.Detach(), ShapeSurface.Plane);
    }

    /// <summary>Gets a polygon through its corners.</summary>
    /// <param name="corners">The corners, at least 3.</param>
    /// <param name="surface">Where it lies.</param>
    /// <returns>The base.</returns>
    internal static ShapeBase Polygon(Vector2[] corners, ShapeSurface surface = ShapeSurface.Plane) => Of(ShapeKind.Polygon, Polyline(corners, close: true), surface);

    /// <summary>Gets closed curves with handles.</summary>
    /// <param name="svg">Their SVG path data.</param>
    /// <param name="units">The transform from the data's units to the base's, y up.</param>
    /// <returns>The base.</returns>
    internal static ShapeBase CurveOutline(string svg, SKMatrix units) => Of(ShapeKind.CurveOutline, Parse(svg, units), ShapeSurface.Plane);

    /// <summary>Gets a symbol's art: closed curves, holes by the even-odd rule.</summary>
    /// <param name="svg">Its SVG path data.</param>
    /// <param name="units">The transform from the data's units to the base's, y up.</param>
    /// <returns>The base.</returns>
    internal static ShapeBase Symbol(string svg, SKMatrix units) => Symbol(Parse(svg, units));

    /// <summary>Gets a symbol's art from its curves: closed curves, holes by the even-odd rule.</summary>
    /// <param name="path">Its curves, in the base's units, y up, with no curve crossing another; the base keeps them.</param>
    /// <returns>The base.</returns>
    internal static ShapeBase Symbol(SKPath path)
    {
        ArgumentNullException.ThrowIfNull(path);
        path.FillType = SKPathFillType.EvenOdd;
        return Of(ShapeKind.Symbol, path, ShapeSurface.Plane);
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

    /// <summary>The base of a kind over its curves: its rings flattened from them.</summary>
    private static ShapeBase Of(ShapeKind kind, SKPath curves, ShapeSurface surface)
    {
        Vector2[][] rings = Flatten(curves, out bool closed);
        return rings.Length > 0 ? new ShapeBase(kind, curves, rings, closed, 0, surface) : throw new InvalidDataException("A shape's curves have no contour.");
    }

    private static string Svg(JsonElement data) => data.GetProperty("svg").GetString() ?? throw new InvalidDataException("A shape's SVG data is empty.");

    private static Vector2[] Points(JsonElement data)
    {
        float[] values = [.. data.GetProperty("points").EnumerateArray().Select(value => value.GetSingle())];
        return [.. Enumerable.Range(0, values.Length / 2).Select(at => new Vector2(values[at * 2], values[(at * 2) + 1]))];
    }

    private static SKPath Parse(string svg) => Parse(svg, SKMatrix.Identity);

    private static SKPath Parse(string svg, SKMatrix units)
    {
        SKPath path = SKPath.ParseSvgPathData(svg) ?? throw new InvalidDataException("A shape's SVG path data does not parse.");
        path.Transform(units);
        return path;
    }

    private static SKPath Polyline(Vector2[] points, bool close)
    {
        if (points.Length < (close ? 3 : 2))
        {
            throw new InvalidDataException("A shape has too few points for its kind.");
        }

        using var path = new SKPathBuilder();
        path.AddPoly([.. points.Select(point => new SKPoint(point.X, point.Y))], close);
        return path.Detach();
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
