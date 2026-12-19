// Copyright (c) Denice.ai. All rights reserved.

using System.Numerics;
using SkiaSharp;

namespace Denice.Desktop.Frames;

/// <summary>
/// The crust's geographic shapes: its coasts and its highlands, the contours of its surface features
/// (<see cref="OrbCrust.Feature"/>), as 2D shapes wrapped onto the planet's shell (<see cref="ShapeSurface.Sphere"/>), so they
/// turn with the planet and lie on the approved surface-features look (Tim: "Okay so surface features (C)..."). Each
/// contour is traced once (marching squares over longitude and latitude) and kept as an object of the shape model: a closed
/// one a polygon, one cut by the poles' edge a line, its material wire at its opacity. They belong to the shell layer: the
/// shell rig's routes carry them a little (<see cref="OrbRigField"/>), the shell's work. It owns its shapes and disposes them.
/// </summary>
internal sealed class OrbCrustMap : IDisposable
{
    /// <summary>The feature level of the coasts: halfway from sea to land.</summary>
    internal const double Coast = 0.5;

    /// <summary>The feature level of the highlands.</summary>
    internal const double Highland = 1.1;

    private const int Step = 3;
    private const int Reach = 81;

    private OrbCrustMap(ShapeObject[] shapes) => Shapes = shapes;

    /// <summary>Gets the shapes: the coasts, then the highlands.</summary>
    internal IReadOnlyList<ShapeObject> Shapes { get; }

    /// <inheritdoc />
    public void Dispose()
    {
        foreach (ShapeObject shape in Shapes)
        {
            shape.Dispose();
        }
    }

    /// <summary>Traces the crust's contours into shapes.</summary>
    /// <param name="color">Their colour.</param>
    /// <returns>The map.</returns>
    internal static OrbCrustMap Create(SKColor color)
    {
        var placement = new ShapePlacement(Vector3.Zero, Quaternion.Identity, (float)OrbParticles.CrustRadius);
        var shapes = new List<ShapeObject>();
        try
        {
            foreach ((string name, double level, double opacity) in new[] { ("coast", Coast, 0.55), ("highland", Highland, 0.3) })
            {
                var material = new ShapeMaterial(ShapeMaterialKind.Wire, color, opacity);
                foreach (Contour contour in Contours(level))
                {
                    shapes.Add(new ShapeObject(name, contour.Closed ? ShapeBase.Polygon(contour.Points, ShapeSurface.Sphere) : ShapeBase.Line(contour.Points, ShapeSurface.Sphere), ShapeDepth.None, material, placement, ShapeFacing.Space, ShapeMoves.Turns | ShapeMoves.Moves));
                }
            }

            var map = new OrbCrustMap([.. shapes]);
            shapes.Clear();
            return map;
        }
        finally
        {
            // A contour that fails leaves the shapes made before it to be released here.
            shapes.ForEach(shape => shape.Dispose());
        }
    }

    private static double FeatureAt(int lon, int lat)
    {
        (double sinLon, double cosLon) = Math.SinCos(lon * Math.PI / 180);
        (double sinLat, double cosLat) = Math.SinCos(lat * Math.PI / 180);
        return OrbCrust.Feature(cosLat * sinLon, sinLat, cosLat * cosLon);
    }

    /// <summary>The contours of the features at a level, each a chain of (longitude, latitude) points, closed or not.</summary>
    private static List<Contour> Contours(double level)
    {
        // Each cell's crossing segments, as pairs of edge points keyed by the edge they lie on.
        var next = new Dictionary<long, long>();
        var place = new Dictionary<long, Vector2>();
        for (int lon = -180; lon < 180; lon += Step)
        {
            for (int lat = -Reach; lat < Reach; lat += Step)
            {
                Cell(lon, lat, level, next, place);
            }
        }

        var contours = new List<Contour>();
        var starts = new HashSet<long>(next.Keys);
        foreach (long target in next.Values)
        {
            starts.Remove(target);
        }

        // Open chains first, from their starts; what is left are closed loops.
        foreach (long start in starts.Concat(next.Keys.ToList()))
        {
            if (!next.ContainsKey(start))
            {
                continue;
            }

            var points = new List<Vector2> { place[start] };
            long at = start;
            bool closed = false;
            while (next.Remove(at, out long to))
            {
                if (to == start)
                {
                    closed = true;
                    break;
                }

                // Longitudes kept continuous across the 180th meridian, so each step is short; the sphere wraps them.
                Vector2 point = place[to];
                float turn = MathF.Round((points[^1].X - point.X) / 360) * 360;
                points.Add(point with { X = point.X + turn });
                at = to;
            }

            if (points.Count >= (closed ? 3 : 2))
            {
                contours.Add(new Contour([.. points], closed));
            }
        }

        return contours;
    }

    /// <summary>One cell's crossings: from each edge where the features rise through the level to the edge where they fall.</summary>
    private static void Cell(int lon, int lat, double level, Dictionary<long, long> next, Dictionary<long, Vector2> place)
    {
        // Corners counter-clockwise from the south-west; edges between them: south, east, north, west.
        ReadOnlySpan<int> lons = [lon, lon + Step, lon + Step, lon];
        ReadOnlySpan<int> lats = [lat, lat, lat + Step, lat + Step];
        Span<double> values = stackalloc double[4];
        for (int corner = 0; corner < 4; corner++)
        {
            values[corner] = FeatureAt(lons[corner], lats[corner]) - level;
        }

        Span<long> crossings = stackalloc long[4];
        int count = 0;
        Span<bool> rising = stackalloc bool[4];
        for (int edge = 0; edge < 4; edge++)
        {
            int a = edge;
            int b = (edge + 1) % 4;
            if ((values[a] >= 0) == (values[b] >= 0))
            {
                continue;
            }

            long key = EdgeKey(lons[a], lats[a], lons[b], lats[b]);
            double share = values[a] / (values[a] - values[b]);
            place[key] = new Vector2((float)(lons[a] + ((lons[b] - lons[a]) * share)), (float)(lats[a] + ((lats[b] - lats[a]) * share)));
            rising[count] = values[b] >= 0;
            crossings[count++] = key;
        }

        // Land kept on the left: each segment runs from an edge entering land to the next edge leaving it.
        for (int at = 0; at + 1 < count; at += 2)
        {
            (long from, long to) = rising[at] ? (crossings[at + 1], crossings[at]) : (crossings[at], crossings[at + 1]);
            next.TryAdd(from, to);
        }
    }

    /// <summary>A key for an edge of the grid, the same from either end, its longitude wrapped round the planet.</summary>
    private static long EdgeKey(int lon1, int lat1, int lon2, int lat2)
    {
        static long Point(int lon, int lat) => ((((lon % 360) + 360) % 360) * 1000L) + lat + 500;
        long a = Point(lon1, lat1);
        long b = Point(lon2, lat2);
        return (Math.Min(a, b) * 1_000_000L) + Math.Max(a, b);
    }

    /// <summary>One contour: its (longitude, latitude) points, and whether it closes on itself.</summary>
    /// <param name="Points">The points.</param>
    /// <param name="Closed">Whether it closes.</param>
    private sealed record Contour(Vector2[] Points, bool Closed);
}
