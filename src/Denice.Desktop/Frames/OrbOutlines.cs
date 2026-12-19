// Copyright (c) Denice.ai. All rights reserved.

using System.Numerics;
using SkiaSharp;

namespace Denice.Desktop.Frames;

/// <summary>
/// Spreads a figure's points over shapes' outlines (<see cref="ShapeObject"/>, a closed 2D base given depth by
/// <see cref="ShapeDepth"/>), the one way a logo's coin and a text's letters become the orb's points: over each shape's front
/// face, and, when asked, its back face and its walls, each share as big as its area, with the shape's colour. Points are
/// drawn with a fixed seed, so the same shapes give the same points, and shuffled, so every part of the figure draws from
/// every part of the core (as the AAIE mark's are, <see cref="OrbMark"/>).
/// </summary>
internal static class OrbOutlines
{
    // The grid each face's area is measured on, across its bounds.
    private const int AreaGrid = 64;

    // The most draws one point is given to land inside its face, so a sliver of a face cannot hold the spread up.
    private const int MostDraws = 10_000;

    /// <summary>Spreads points over the shapes.</summary>
    /// <param name="shapes">The shapes, each a closed 2D base, in the figure's units.</param>
    /// <param name="count">How many points.</param>
    /// <param name="sides">Whether the shapes' back faces and walls take points too, or only their front faces.</param>
    /// <param name="seed">The draws' seed.</param>
    /// <returns>The points, shuffled.</returns>
    /// <exception cref="InvalidDataException">No shape has any area to put a point on.</exception>
    internal static FigurePoint[] Sample(IReadOnlyList<ShapeObject> shapes, int count, bool sides, uint seed)
    {
        ArgumentNullException.ThrowIfNull(shapes);
        var random = new SeededRandom(seed);

        // The outlines stay with their shapes' bases, which own them; a surface names its outline by place in this list and
        // is handed it at each draw, so no surface keeps a path it does not own (DN0115).
        ShapeObject[] closed = [.. shapes.Where(shape => shape.Base is { Closed: true, Curves: not null })];
        SKPath[] outlines = [.. closed.Select(shape => shape.Base.Curves!)];
        Surface[] surfaces = [.. closed.SelectMany((shape, outline) => Surfaces(shape, outlines[outline], outline, sides))];
        double total = surfaces.Sum(surface => surface.Area);
        if (!(total > 0))
        {
            throw new InvalidDataException("The figure's shapes have no area to put a point on.");
        }

        var points = new List<FigurePoint>(count);
        double before = 0;
        foreach (Surface surface in surfaces)
        {
            int from = (int)Math.Round(before / total * count);
            before += surface.Area;
            int to = (int)Math.Round(before / total * count);
            for (int point = from; point < to; point++)
            {
                points.Add(surface.Draw(outlines[surface.Outline], random));
            }
        }

        FigurePoint[] shuffled = [.. points];
        for (int index = shuffled.Length - 1; index > 0; index--)
        {
            int other = (int)Math.Floor(random.Next() * (index + 1));
            (shuffled[index], shuffled[other]) = (shuffled[other], shuffled[index]);
        }

        return shuffled;
    }

    /// <summary>A shape's surfaces: its front face, and, with its sides, its back face and its walls.</summary>
    private static IEnumerable<Surface> Surfaces(ShapeObject shape, SKPath curves, int outline, bool sides)
    {
        Matrix4x4 world = shape.Placement.World(Quaternion.Identity);
        Matrix4x4 front = shape.Placements[0] * world;
        Matrix4x4 back = shape.Placements[^1] * world;
        float size = shape.Placement.Size;
        double face = FaceArea(curves) * size * size;
        SKColor light = shape.Material.Color;
        yield return new Face(outline, front, face, light);
        if (!sides || shape.Placements.Length < 2)
        {
            yield break;
        }

        yield return new Face(outline, back, face, light);
        double depth = Vector3.Distance(Vector3.Transform(Vector3.Zero, front), Vector3.Transform(Vector3.Zero, back));
        double perimeter = Perimeter(curves);
        yield return new Wall(outline, front, back, perimeter, perimeter * size * depth, light);
    }

    /// <summary>A face's area, from how much of a grid across its bounds lies inside it.</summary>
    private static double FaceArea(SKPath curves)
    {
        SKRect bounds = curves.Bounds;
        int inside = 0;
        for (int row = 0; row < AreaGrid; row++)
        {
            for (int column = 0; column < AreaGrid; column++)
            {
                float x = bounds.Left + ((column + 0.5f) * bounds.Width / AreaGrid);
                float y = bounds.Top + ((row + 0.5f) * bounds.Height / AreaGrid);
                inside += curves.Contains(x, y) ? 1 : 0;
            }
        }

        return (double)bounds.Width * bounds.Height * inside / (AreaGrid * AreaGrid);
    }

    private static double Perimeter(SKPath curves)
    {
        double length = 0;
        using var measure = new SKPathMeasure(curves, true);
        do
        {
            length += measure.Length;
        }
        while (measure.NextContour());

        return length;
    }

    /// <summary>One surface of a shape the points spread over, its area in the figure's units.</summary>
    /// <param name="Outline">The place of the surface's outline in the list of outlines it is drawn from.</param>
    /// <param name="Area">The surface's area.</param>
    private abstract record Surface(int Outline, double Area)
    {
        /// <summary>Draws one point on the surface.</summary>
        /// <param name="curves">The surface's outline, owned by its shape's base.</param>
        /// <param name="random">The draws.</param>
        /// <returns>The point.</returns>
        internal abstract FigurePoint Draw(SKPath curves, SeededRandom random);
    }

    /// <summary>A face: a point drawn inside the outline, on the face's plane.</summary>
    private sealed record Face(int Outline, Matrix4x4 Place, double Area, SKColor Light) : Surface(Outline, Area)
    {
        internal override FigurePoint Draw(SKPath curves, SeededRandom random)
        {
            SKRect bounds = curves.Bounds;
            float x = bounds.MidX;
            float y = bounds.MidY;
            for (int draw = 0; draw < MostDraws; draw++)
            {
                x = bounds.Left + (float)(random.Next() * bounds.Width);
                y = bounds.Top + (float)(random.Next() * bounds.Height);
                if (curves.Contains(x, y))
                {
                    break;
                }
            }

            return new FigurePoint(Vector3.Transform(new Vector3(x, y, 0), Place), Light);
        }
    }

    /// <summary>A wall: a point on the outline, between the front face's plane and the back's.</summary>
    private sealed record Wall(int Outline, Matrix4x4 Front, Matrix4x4 Back, double Length, double Area, SKColor Light) : Surface(Outline, Area)
    {
        internal override FigurePoint Draw(SKPath curves, SeededRandom random)
        {
            double along = random.Next() * Length;
            SKPoint at = SKPoint.Empty;
            using var measure = new SKPathMeasure(curves, true);
            do
            {
                if (along <= measure.Length)
                {
                    at = measure.GetPosition((float)along);
                    break;
                }

                along -= measure.Length;
            }
            while (measure.NextContour());

            var point = new Vector3(at.X, at.Y, 0);
            return new FigurePoint(Vector3.Lerp(Vector3.Transform(point, Front), Vector3.Transform(point, Back), (float)random.Next()), Light);
        }
    }
}
