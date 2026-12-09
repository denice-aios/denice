// Copyright (c) Denice.ai. All rights reserved.

using System.Numerics;
using SkiaSharp;

namespace Denice.Desktop.Frames;

/// <summary>
/// Draws the scene's objects (<see cref="ShapeObject"/>) as a frame sees them (<see cref="ShapeView"/>). A 2D object's
/// faces are drawn whole through the plane's transform (Skia's path: curves, holes and all); its walls, the quads between
/// its rings at its depth's placements, are drawn far to near between its far face and its near one, each shaded by how
/// squarely it faces the viewer; its outlines, and every path, are strips of light (<see cref="OrbLines"/>) through its
/// rings' kept points. Every surface, wall and line is drawn with its material at its opacity, at any level. A Degraded
/// jerk shoves a whole object in slices as it shoves every point: the object is drawn once for each slice it crosses,
/// clipped to the slice and moved by its shove. Its buffers are kept from object to object. Used by one thread at a time.
/// </summary>
internal sealed class ShapePainter : IDisposable
{
    private readonly OrbLines _lines;
    private readonly SKPaint _paint = new() { IsAntialias = true };
    private Vector3[] _turned = new Vector3[256];
    private SKPoint[] _shown = new SKPoint[256];
    private SKPoint[] _strip = new SKPoint[257];
    private float[] _widths = new float[257];
    private SKColor[] _colors = new SKColor[257];
    private float[] _bentX = new float[257];
    private float[] _bentY = new float[257];
    private float[] _bentZ = new float[257];
    private float[] _depths = new float[256];
    private int[] _order = new int[256];
    private SKPoint[] _wallPoints = new SKPoint[1024];
    private SKColor[] _wallColors = new SKColor[1024];
    private ushort[] _wallIndices = new ushort[1536];

    /// <summary>Initializes a new instance of the <see cref="ShapePainter"/> class.</summary>
    /// <param name="lines">The strips the outlines and paths are gathered into, drawn with the frame's other lines.</param>
    internal ShapePainter(OrbLines lines) => _lines = lines;

    /// <summary>Gets the wall and face vertices handed to Skia since the last <see cref="Reset"/>.</summary>
    internal int Handed { get; private set; }

    /// <inheritdoc />
    public void Dispose()
    {
        _paint.Dispose();
    }

    /// <summary>Starts counting a frame's vertices again.</summary>
    internal void Reset() => Handed = 0;

    /// <summary>Draws an object: its surfaces now, its outlines into the frame's strips.</summary>
    /// <param name="canvas">The canvas, in scene coordinates.</param>
    /// <param name="shape">The object.</param>
    /// <param name="world">Its transform into the orb's units as seen: its placement, its turns and its layer's.</param>
    /// <param name="view">How the frame sees it.</param>
    /// <param name="light">The light it is drawn with, 0 to 1, before its material's opacity.</param>
    /// <param name="lineWidth">Its lines' half-width, in points.</param>
    /// <param name="jerk">A Degraded jerk, or <see langword="null"/>.</param>
    /// <param name="amber">How far Degraded has come in, 0 to 1.</param>
    /// <param name="index">Its index among the frame's objects, which picks whether it turns amber.</param>
    internal void Draw(SKCanvas canvas, ShapeObject shape, Matrix4x4 world, in ShapeView view, double light, float lineWidth, OrbJerk? jerk, double amber, int index)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        ArgumentNullException.ThrowIfNull(shape);
        if (!(light * shape.Material.Opacity > 0.001))
        {
            return;
        }

        if (shape.Base.Dimension == 0)
        {
            DrawPoint(canvas, shape, world, view, light, jerk, amber, index);
            return;
        }

        if (shape.Material.Fills && shape.Base.Dimension == 2 && shape.Base.Surface == ShapeSurface.Plane)
        {
            if (jerk is { } shoving)
            {
                DrawSliced(canvas, shape, world, view, light, shoving, amber, index);
            }
            else
            {
                DrawSurfaces(canvas, shape, world, view, light, amber, index);
            }
        }

        if (shape.Material.Outlines || shape.Base.Dimension < 2 || shape.Base.Surface != ShapeSurface.Plane)
        {
            AddOutlines(shape, world, Matrix4x4.Identity, view, new Outline(light, lineWidth, jerk, amber, index), null, 0);
        }
    }

    /// <summary>
    /// Draws an object's outlines carried by its layer's rig: each point placed in the layer, moved there by a share of the
    /// rig's field (<see cref="OrbRigField"/>), then turned as the layer turns.
    /// </summary>
    /// <param name="shape">The object.</param>
    /// <param name="local">Its transform into its layer's units, before the layer turns.</param>
    /// <param name="turn">The layer's turn into the orb's units as seen.</param>
    /// <param name="view">How the frame sees it.</param>
    /// <param name="outline">The light, width, jerk, amber and index it is drawn with.</param>
    /// <param name="bend">The layer rig's field.</param>
    /// <param name="share">The share of the field it moves by.</param>
    internal void DrawCarried(ShapeObject shape, Matrix4x4 local, Matrix4x4 turn, in ShapeView view, in Outline outline, OrbRigField bend, float share)
    {
        ArgumentNullException.ThrowIfNull(shape);
        if (outline.Light * shape.Material.Opacity > 0.001)
        {
            AddOutlines(shape, local, turn, view, outline, bend, share);
        }
    }

    /// <summary>
    /// Adds a path through points to the frame's strips: each point shown, shoved by the jerk, with its own width and colour.
    /// </summary>
    /// <param name="places">The path's points, shown.</param>
    /// <param name="halfWidths">Its half-width at each.</param>
    /// <param name="colors">Its colour and light at each.</param>
    internal void AddPath(ReadOnlySpan<SKPoint> places, ReadOnlySpan<float> halfWidths, ReadOnlySpan<SKColor> colors)
    {
        if (places.Length >= 2)
        {
            _lines.Add(places, halfWidths, colors);
        }
    }

    private static void Grow<T>(ref T[] buffer, int length)
    {
        if (buffer.Length < length)
        {
            Array.Resize(ref buffer, Math.Max(length, buffer.Length * 2));
        }
    }

    /// <summary>The scene rectangle an object's rings show in.</summary>
    private static SKRect Bounds(ShapeObject shape, Matrix4x4 world, in ShapeView view)
    {
        var bounds = new SKRect(float.MaxValue, float.MaxValue, float.MinValue, float.MinValue);
        for (int placement = 0; placement < shape.Placements.Length; placement++)
        {
            for (int ring = 0; ring < shape.Base.Rings.Count; ring++)
            {
                foreach (Vector3 point in shape.Ring(placement, ring))
                {
                    SKPoint shown = view.Project(Vector3.Transform(point, world));
                    bounds = new SKRect(Math.Min(bounds.Left, shown.X), Math.Min(bounds.Top, shown.Y), Math.Max(bounds.Right, shown.X), Math.Max(bounds.Bottom, shown.Y));
                }
            }
        }

        return bounds;
    }

    /// <summary>How squarely a plane with a normal at a point faces the camera, signed: above 0 toward it.</summary>
    private static float Facing(Vector3 normal, Vector3 at, double cameraZ)
    {
        Vector3 toCamera = new Vector3(0, 0, (float)cameraZ) - at;
        float lengths = normal.Length() * toCamera.Length();
        return lengths > 0 ? Vector3.Dot(normal, toCamera) / lengths : 0;
    }

    /// <summary>The object drawn once for each jerk slice it crosses: clipped to the slice and moved by its shove.</summary>
    private void DrawSliced(SKCanvas canvas, ShapeObject shape, Matrix4x4 world, in ShapeView view, double light, OrbJerk jerk, double amber, int index)
    {
        SKRect bounds = Bounds(shape, world, view);
        double unit = view.Unit;
        int low = int.MaxValue;
        int high = int.MinValue;
        ReadOnlySpan<SKPoint> corners = [new(bounds.Left, bounds.Top), new(bounds.Right, bounds.Top), new(bounds.Left, bounds.Bottom), new(bounds.Right, bounds.Bottom)];
        foreach (SKPoint corner in corners)
        {
            int slice = jerk.Slice((corner.X - view.Centre.X) / unit, (view.Centre.Y - corner.Y) / unit);
            low = Math.Min(low, slice);
            high = Math.Max(high, slice);
        }

        float reach = (float)((bounds.Width + bounds.Height) / unit);
        for (int slice = low; slice <= high; slice++)
        {
            jerk.Band(slice, out double from, out double to, out SKPoint way, out SKPoint along);
            SKPoint shove = jerk.SliceShove(slice);

            // The slice's band, in a frame along and across it as seen: along the slices, then across them.
            var band = new SKMatrix((float)(unit * along.X), (float)(unit * way.X), view.Centre.X, (float)(-unit * along.Y), (float)(-unit * way.Y), view.Centre.Y, 0, 0, 1);
            canvas.Save();
            canvas.Concat(in band);
            canvas.ClipRect(new SKRect(-reach, (float)Math.Min(from, to), reach, (float)Math.Max(from, to)), SKClipOperation.Intersect, antialias: false);
            SKMatrix back = band.Invert();
            canvas.Concat(in back);
            canvas.Translate((float)(shove.X * unit), (float)(-shove.Y * unit));
            DrawSurfaces(canvas, shape, world, view, light, amber, index);
            canvas.Restore();
        }
    }

    /// <summary>A point: a round spot of its material's light, brightest at its centre, as wide as its size, facing the viewer.</summary>
    private void DrawPoint(SKCanvas canvas, ShapeObject shape, Matrix4x4 world, in ShapeView view, double light, OrbJerk? jerk, double amber, int index)
    {
        Vector3 centre = Vector3.Transform(Vector3.Zero, world);
        SKPoint shown = view.Jerked(view.Project(centre), jerk);
        float radius = Math.Abs(view.Project(centre + new Vector3((Vector3.Transform(Vector3.UnitX, world) - centre).Length(), 0, 0)).X - view.Project(centre).X);
        SKColor color = OrbAmber.Of(index, shape.Material.Color, shape.Material.Surface(light, 1), amber);
        using var glow = SKShader.CreateRadialGradient(shown, Math.Max(radius, 0.5f), [color, color.WithAlpha((byte)(color.Alpha / 3)), color.WithAlpha(0)], [0, 0.35f, 1], SKShaderTileMode.Clamp);
        _paint.Shader = glow;
        _paint.Style = SKPaintStyle.Fill;
        _paint.BlendMode = shape.Material.Blend;
        _paint.Color = SKColors.White;
        canvas.DrawCircle(shown, Math.Max(radius, 0.5f), _paint);
        _paint.Shader = null;
    }

    /// <summary>The faces turned away, then the walls far to near, then the faces turned toward the viewer.</summary>
    private void DrawSurfaces(SKCanvas canvas, ShapeObject shape, Matrix4x4 world, in ShapeView view, double light, double amber, int index)
    {
        DrawFaces(canvas, shape, world, view, light, amber, index, toward: false);
        DrawWalls(canvas, shape, world, view, light, amber, index);
        DrawFaces(canvas, shape, world, view, light, amber, index, toward: true);
    }

    private void DrawFaces(SKCanvas canvas, ShapeObject shape, Matrix4x4 world, in ShapeView view, double light, double amber, int index, bool toward)
    {
        SKPath curves = shape.Base.Curves!;
        foreach (int face in shape.Faces)
        {
            Matrix4x4 place = shape.Placements[face] * world;
            var origin = new Vector3(place.M41, place.M42, place.M43);
            Vector3 normal = Vector3.Cross(new Vector3(place.M11, place.M12, place.M13), new Vector3(place.M21, place.M22, place.M23));
            float facing = Facing(normal, origin, view.CameraZ);
            if ((facing > 0) != toward)
            {
                continue;
            }

            double square = Math.Abs(facing);
            _paint.Shader = null;
            _paint.Style = SKPaintStyle.Fill;
            _paint.BlendMode = shape.Material.Blend;
            _paint.Color = OrbAmber.Of(index, shape.Material.Shade(square), shape.Material.Surface(light, square), amber);
            SKMatrix plane = view.Plane(place);
            canvas.Save();
            canvas.Concat(in plane);
            canvas.DrawPath(curves, _paint);
            canvas.Restore();
            Handed += curves.PointCount;
        }
    }

    /// <summary>The walls between each pair of neighbouring placements, far to near, each quad shaded by its facing.</summary>
    private void DrawWalls(SKCanvas canvas, ShapeObject shape, Matrix4x4 world, in ShapeView view, double light, double amber, int index)
    {
        if (shape.Placements.Length < 2)
        {
            return;
        }

        for (int ring = 0; ring < shape.Base.Rings.Count; ring++)
        {
            int count = shape.Base.Rings[ring].Length;
            int quads = count * (shape.Placements.Length - 1);
            Grow(ref _turned, count * shape.Placements.Length);
            Grow(ref _shown, count * shape.Placements.Length);
            Grow(ref _depths, quads);
            Grow(ref _order, quads);
            Grow(ref _wallPoints, quads * 4);
            Grow(ref _wallColors, quads * 4);
            Grow(ref _wallIndices, quads * 6);
            for (int placement = 0; placement < shape.Placements.Length; placement++)
            {
                ReadOnlySpan<Vector3> points = shape.Ring(placement, ring);
                for (int at = 0; at < count; at++)
                {
                    Vector3 turned = Vector3.Transform(points[at], world);
                    _turned[(placement * count) + at] = turned;
                    _shown[(placement * count) + at] = view.Project(turned);
                }
            }

            SortWalls(count, quads);
            int vertices = 0;
            int indices = 0;
            for (int sorted = 0; sorted < quads; sorted++)
            {
                if (vertices + 4 > ushort.MaxValue)
                {
                    FlushWalls(canvas, shape, vertices, indices);
                    vertices = 0;
                    indices = 0;
                }

                AddWall(shape, view, light, amber, index, count, _order[sorted], vertices, indices);
                vertices += 4;
                indices += 6;
            }

            FlushWalls(canvas, shape, vertices, indices);
        }
    }

    /// <summary>A ring's wall quads ordered far to near, by their corners' summed depth.</summary>
    private void SortWalls(int count, int quads)
    {
        for (int quad = 0; quad < quads; quad++)
        {
            int near = ((quad / count) * count) + (quad % count);
            int next = ((quad / count) * count) + (((quad % count) + 1) % count);
            _depths[quad] = _turned[near].Z + _turned[next].Z + _turned[near + count].Z + _turned[next + count].Z;
            _order[quad] = quad;
        }

        Array.Sort(_depths, _order, 0, quads);
    }

    /// <summary>One wall quad, shaded by how squarely it faces the viewer, into the walls' vertices.</summary>
    private void AddWall(ShapeObject shape, ShapeView view, double light, double amber, int index, int count, int quad, int vertices, int indices)
    {
        int near = ((quad / count) * count) + (quad % count);
        int next = ((quad / count) * count) + (((quad % count) + 1) % count);
        Vector3 normal = Vector3.Cross(_turned[next] - _turned[near], _turned[near + count] - _turned[near]);
        double square = Math.Abs(Facing(normal, _turned[near], view.CameraZ));
        SKColor color = OrbAmber.Of(index, shape.Material.Shade(square), shape.Material.Surface(light, square), amber);
        ReadOnlySpan<int> corners = [near, next, next + count, near + count];
        for (int corner = 0; corner < 4; corner++)
        {
            _wallPoints[vertices + corner] = _shown[corners[corner]];
            _wallColors[vertices + corner] = color;
        }

        ReadOnlySpan<int> triangles = [0, 1, 2, 0, 2, 3];
        for (int corner = 0; corner < 6; corner++)
        {
            _wallIndices[indices + corner] = (ushort)(vertices + triangles[corner]);
        }
    }

    private void FlushWalls(SKCanvas canvas, ShapeObject shape, int vertices, int indices)
    {
        if (indices == 0)
        {
            return;
        }

        _paint.Shader = null;
        _paint.Style = SKPaintStyle.Fill;
        _paint.Color = SKColors.White;
        _paint.BlendMode = shape.Material.Blend;

        // The indexes past this batch's make triangles of no area, so the kept arrays are handed whole.
        Array.Clear(_wallIndices, indices, _wallIndices.Length - indices);
        canvas.DrawVertices(SKVertexMode.Triangles, _wallPoints, null, _wallColors, SKBlendMode.Dst, _wallIndices, _paint);
        Handed += vertices;
    }

    /// <summary>Each ring at each placement as a strip of light: a closed ring back to its first point.</summary>
    private void AddOutlines(ShapeObject shape, Matrix4x4 local, Matrix4x4 turn, in ShapeView view, in Outline outline, OrbRigField? bend, float share)
    {
        double edge = shape.Material.Outlines ? shape.Material.Edge(outline.Light) : shape.Material.Surface(outline.Light, 1);
        bool closed = shape.Base.Closed;
        bool sphere = shape.Base.Surface == ShapeSurface.Sphere;
        for (int placement = 0; placement < shape.Placements.Length; placement++)
        {
            for (int ring = 0; ring < shape.Base.Rings.Count; ring++)
            {
                ReadOnlySpan<Vector3> points = shape.Ring(placement, ring);
                int count = points.Length + (closed ? 1 : 0);
                Grow(ref _strip, count);
                Grow(ref _widths, count);
                Grow(ref _colors, count);
                Grow(ref _bentX, count);
                Grow(ref _bentY, count);
                Grow(ref _bentZ, count);
                for (int at = 0; at < count; at++)
                {
                    Vector3 placed = Vector3.Transform(points[at % points.Length], local);
                    _bentX[at] = placed.X;
                    _bentY[at] = placed.Y;
                    _bentZ[at] = placed.Z;
                }

                bend?.Move(_bentX.AsSpan(0, count), _bentY.AsSpan(0, count), _bentZ.AsSpan(0, count), share);
                for (int at = 0; at < count; at++)
                {
                    Vector3 turned = Vector3.Transform(new Vector3(_bentX[at], _bentY[at], _bentZ[at]), turn);
                    _strip[at] = view.Jerked(view.Project(turned), outline.Jerk);
                    _widths[at] = outline.Width;
                    double lit = sphere ? Math.Min(1, OrbCrust.Lit(turned.X, turned.Y, turned.Z)) * (0.6 + (0.4 * Math.Clamp(turned.Z / shape.Placement.Size, -1, 1))) : 1;
                    _colors[at] = OrbAmber.Of(outline.Index, shape.Material.Color, edge * lit, outline.Amber);
                }

                AddPath(_strip.AsSpan(0, count), _widths.AsSpan(0, count), _colors.AsSpan(0, count));
            }
        }
    }

    /// <summary>How an object's outlines are drawn: their light, half-width, the jerk, the amber and the object's index.</summary>
    /// <param name="Light">The light, 0 to 1, before the material's opacity.</param>
    /// <param name="Width">The half-width, in points.</param>
    /// <param name="Jerk">A Degraded jerk, or <see langword="null"/>.</param>
    /// <param name="Amber">How far Degraded has come in.</param>
    /// <param name="Index">The object's index, which picks whether it turns amber.</param>
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    internal readonly record struct Outline(double Light, float Width, OrbJerk? Jerk, double Amber, int Index);
}
