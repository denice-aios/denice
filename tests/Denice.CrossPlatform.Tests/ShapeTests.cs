// Copyright (c) Denice.ai. All rights reserved.

using System.Numerics;
using System.Text.Json;
using Denice.Desktop.Frames;
using FluentAssertions;
using SkiaSharp;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The shape model (on every OS): every object is a base (a point, a path or a 2D outline) plus one way of giving it
/// depth plus a material; bases come from data; each depth places the base's plane as it should; transparency at any level
/// is drawn on every material, and an opacity outside 0 to 1 is refused; a face is drawn whole through its plane's
/// perspective; and a jerk draws a whole object in its slices.
/// </summary>
public sealed class ShapeTests
{
    private const int Size = 96;
    private static readonly SKColor Ground = new(20, 20, 20);

    [Fact]
    public void EveryKindOfBase_ComesFromData()
    {
        string[] data =
        [
            """{"kind": "point"}""",
            """{"kind": "line", "points": [0, 0, 1, 1]}""",
            """{"kind": "curve", "svg": "M0 0 C1 0 1 1 0 1"}""",
            """{"kind": "string", "count": 12}""",
            """{"kind": "circle", "radius": 1}""",
            """{"kind": "rectangle", "width": 2, "height": 1}""",
            """{"kind": "polygon", "points": [0, 0, 1, 0, 0, 1]}""",
            """{"kind": "curveOutline", "svg": "M0 0 C1 0 1 1 0 1 Z"}""",
            """{"kind": "symbol", "svg": "M-1 -1 H1 V1 H-1 Z M-0.5 -0.5 H0.5 V0.5 H-0.5 Z"}""",
        ];
        ShapeKind[] kinds = [.. data.Select(KindOf)];

        kinds.Should().Equal(Enum.GetValues<ShapeKind>());
        using (ShapeBase symbol = ShapeBase.FromData(JsonDocument.Parse(data[8]).RootElement, SKMatrix.Identity))
        {
            symbol.Rings.Should().HaveCount(2, "a symbol keeps its holes");
        }

        using ShapeBase rectangle = ShapeBase.Rectangle(2, 1);
        rectangle.Rings[0].Should().HaveCount(4, "a straight run is kept as its ends only");
        FluentActions.Invoking(() => ShapeBase.FromData(JsonDocument.Parse("""{"kind": "torus"}""").RootElement, SKMatrix.Identity)).Should().Throw<InvalidDataException>();
    }

    [Fact]
    public void EachBase_DrawsItsCurvesExactlyAsThePathItWasMadeFrom_FromOnePathMadeInItsConstructorAndReleasedInDispose()
    {
        // The base makes its path once, in its constructor, from the tracing of its curves: the same pixels, and the same
        // points handed to Skia, as the path made directly. The arc parses to conics, the symbol fills even-odd. Drawing
        // makes nothing: the same path is drawn every time, until the base's Dispose releases it.
        const string Arcs = "M-1 0 A1 1 0 0 1 1 0 Q0 1 -1 0 Z";
        const string Holed = "M-1 -1 H1 V1 H-1 Z M-0.5 -0.5 H0.5 V0.5 H-0.5 Z";
        var units = new SKMatrix(0.9f, 0.1f, 0.05f, -0.2f, -0.8f, 0.1f, 0, 0, 1);
        (ShapeBase Base, Func<SKPath> Made)[] cases =
        [
            (ShapeBase.Circle(0.9f), () => Built(path => path.AddCircle(0, 0, 0.9f, SKPathDirection.Clockwise))),
            (ShapeBase.Rectangle(1.6f, 1), () => Built(path => path.AddRect(SKRect.Create(-0.8f, -0.5f, 1.6f, 1), SKPathDirection.Clockwise))),
            (ShapeBase.Polygon([new Vector2(-1, -1), new Vector2(1, -0.5f), new Vector2(0, 1)]), () => Built(path => path.AddPoly([new SKPoint(-1, -1), new SKPoint(1, -0.5f), new SKPoint(0, 1)], true))),
            (ShapeBase.Curve("M0 0 C1 0 1 1 0 1"), () => Parsed("M0 0 C1 0 1 1 0 1", SKMatrix.Identity, SKPathFillType.Winding)),
            (ShapeBase.CurveOutline(Arcs, units), () => Parsed(Arcs, units, SKPathFillType.Winding)),
            (ShapeBase.Symbol(Holed, units), () => Parsed(Holed, units, SKPathFillType.EvenOdd)),
        ];

        using var paint = new SKPaint { IsAntialias = true, Color = SKColors.White, Style = SKPaintStyle.Fill };
        try
        {
            foreach ((ShapeBase shape, Func<SKPath> made) in cases)
            {
                using SKPath path = made();
                SKPath kept = Curves(shape);
                Drawn(canvas => shape.DrawCurves(canvas, paint), canvas => canvas.DrawPath(path, paint)).Should().Be(0, $"a {shape.Kind} is drawn from its curves as from the path it was made from");
                Drawn(canvas => shape.DrawCurves(canvas, paint), _ => { }).Should().BePositive($"a {shape.Kind} draws something");
                shape.CurvePoints.Should().Be(path.PointCount);
                Curves(shape).Should().BeSameAs(kept, $"drawing a {shape.Kind} makes no path");
                shape.Dispose();
                kept.Handle.Should().Be(0, $"a {shape.Kind}'s Dispose releases its path");
            }
        }
        finally
        {
            foreach ((ShapeBase shape, _) in cases)
            {
                shape.Dispose();
            }
        }

        using ShapeBase point = ShapeBase.Point();
        using var pixel = new SKBitmap(1, 1);
        using var onPixel = new SKCanvas(pixel);
        FluentActions.Invoking(() => point.DrawCurves(onPixel, paint)).Should().Throw<InvalidOperationException>("a point has no curves");
    }

    [Fact]
    public void EachDepth_PlacesTheBasesPlane()
    {
        ShapeDepth.None.Placements().Should().HaveCount(1);
        Matrix4x4[] coin = ShapeDepth.Extrude(2).Placements();
        coin.Select(at => at.M43).Should().Equal([1f, -1f], "an extrusion's faces lie half its thickness in front and behind");
        new ShapeDepth(ShapeDepthKind.Taper, 2, 0.5f).Placements()[1].M11.Should().Be(0.5f, "a taper's back face is narrowed");
        Matrix4x4[] turned = new ShapeDepth(ShapeDepthKind.Revolve, Steps: 8).Placements();
        turned.Should().HaveCount(9);
        turned[^1].Should().Be(turned[0], "a revolution comes round to where it began");
        new ShapeDepth(ShapeDepthKind.Sweep, Path: [Vector3.Zero, Vector3.UnitZ, 2 * Vector3.UnitZ]).Placements().Should().HaveCount(3);

        using var square = new ShapeObject("square", ShapeBase.Rectangle(1, 1), ShapeDepth.Extrude(1), Material(ShapeMaterialKind.Solid, 1), ShapePlacement.Centred(1), ShapeFacing.Space, ShapeMoves.Turns);
        square.Faces.Should().Equal([0, 1], "an extruded outline has a front face and a back face");
        using var vase = new ShapeObject("vase", ShapeBase.Rectangle(1, 1), new ShapeDepth(ShapeDepthKind.Revolve, Steps: 6), Material(ShapeMaterialKind.Glass, 1), ShapePlacement.Centred(1), ShapeFacing.Space, ShapeMoves.None);
        vase.Faces.Should().BeEmpty("a revolution closes on itself");
    }

    [Fact]
    public void TransparencyAtAnyLevel_IsDrawnOnEveryMaterial()
    {
        // Tim: "Transparancy levels will not be an option... THEY ARE A MANDATE".
        foreach (ShapeMaterialKind kind in Enum.GetValues<ShapeMaterialKind>())
        {
            int[] levels = [.. new[] { 0, 0.25, 0.5, 0.75, 1 }.Select(opacity => Brightness(Draw(Material(kind, opacity))))];
            levels[0].Should().Be(Brightness(Ground) * Size * Size, $"{kind} at no opacity leaves what is behind it");
            levels.Should().BeInAscendingOrder($"{kind} shows more at each higher opacity");
            levels.Distinct().Should().HaveCount(levels.Length, $"{kind} takes every level between");
        }

        FluentActions.Invoking(() => Material(ShapeMaterialKind.Solid, 1.2)).Should().Throw<ArgumentOutOfRangeException>();
        FluentActions.Invoking(() => Material(ShapeMaterialKind.Glow, -0.1)).Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void AFace_IsDrawnWholeThroughItsPlanesPerspective_AndAJerkDrawsItInItsSlices()
    {
        var view = new ShapeView(new SKPoint(Size / 2f, Size / 2f), Size, 10);
        SKPoint corner = view.Project(new Vector3(1, 1, 0));
        SKMatrix plane = view.Plane(Matrix4x4.CreateRotationY(0.7f));
        var turned = Vector3.Transform(new Vector3(1, 1, 0), Matrix4x4.CreateRotationY(0.7f));
        SKPoint through = plane.MapPoint(1, 1);
        SKPoint projected = view.Project(turned);
        through.X.Should().BeApproximately(projected.X, 1e-3f, "the plane's transform shows a point where projecting it does");
        through.Y.Should().BeApproximately(projected.Y, 1e-3f);
        corner.X.Should().BeGreaterThan(Size / 2f);

        ShapeMaterial solid = Material(ShapeMaterialKind.Solid, 1);
        using SKBitmap still = Draw(solid);
        using SKBitmap jerked = Draw(solid, OrbJerk.Of(new OrbDegradedLook(1, 5, 0.3), 1));
        Difference(still, jerked).Should().BeGreaterThan(0, "a jerk shoves the face's slices");
    }

    [Fact]
    public void ALine_BreaksWhereItCrossesASliceEdgeWhileAShoveIsNotZero_AndIsWholeAtZero()
    {
        var centre = new SKPoint(Size / 2f, Size / 2f);
        SKPoint[] across = [.. Enumerable.Range(0, 9).Select(at => new SKPoint(centre.X + ((at - 4) * 3), centre.Y + ((at - 4) * 40)))];
        float[] widths = [.. across.Select(_ => 1f)];
        SKColor[] colors = [.. across.Select(_ => SKColors.White)];
        var shoving = new OrbSlices(OrbJerk.Of(new OrbDegradedLook(1, 3, 0.2), 1), centre, 4);
        var still = new OrbSlices(null, centre, 4);
        shoving.Cutting.Should().BeTrue();
        still.Cutting.Should().BeFalse("no jerk once Degraded has come out");

        OrbLines broken = OrbLines.Create(64, across.Length);
        broken.Add(across, widths, colors, shoving);
        OrbLines whole = OrbLines.Create(64, across.Length);
        whole.Add(across, widths, colors, still);
        OrbLines link = OrbLines.Create(64);
        link.Add(across[0], across[^1], 1, SKColors.White, shoving);

        int differing = Enumerable.Range(0, across.Length - 1).Count(at => Differ(shoving, across[at], across[at + 1]));
        differing.Should().BePositive("the line crosses slices shoved apart");
        broken.Count.Should().BeGreaterThan(1, "a piece for each run of slices, each moved by its own slice's shove");
        whole.Count.Should().Be(1, "at zero the pieces line up and the line is whole");
        link.Count.Should().BeGreaterThan(1, "a crust link breaks the same way");
        across.Should().Contain(point => shoving.Shoved(point) != point, "some of the line's pieces are shoved");
    }

    internal static ShapeMaterial Material(ShapeMaterialKind kind, double opacity) => new(kind, new SKColor(200, 160, 120), opacity);

    private static SKBitmap Draw(ShapeMaterial material, OrbJerk? jerk = null)
    {
        using var shape = new ShapeObject("tile", ShapeBase.Rectangle(1.2f, 1.2f), ShapeDepth.Extrude(0.3f), material, ShapePlacement.Centred(1), ShapeFacing.Space, ShapeMoves.None);
        var bitmap = new SKBitmap(new SKImageInfo(Size, Size, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(Ground);
        OrbLines lines = OrbLines.Create(16, 64);
        using (var painter = new ShapePainter(lines))
        {
            ShapeView view = new ShapeView(new SKPoint(Size / 2f, Size / 2f), Size * 2, 10).TornBy(jerk);
            painter.Draw(canvas, shape, Matrix4x4.CreateRotationY(0.3f) * Matrix4x4.CreateScale(3), view, 1, 1.5f, 0, 0);
        }

        using var paint = new SKPaint { BlendMode = SKBlendMode.Plus };
        lines.Draw(canvas, paint);
        canvas.Flush();
        return bitmap;
    }

    private static ShapeKind KindOf(string data)
    {
        using ShapeBase shapeBase = ShapeBase.FromData(JsonDocument.Parse(data).RootElement, SKMatrix.Identity);
        return shapeBase.Kind;
    }

    // The path a base made in its constructor and keeps.
    private static SKPath Curves(ShapeBase shapeBase) =>
        (SKPath)typeof(ShapeBase).GetField("_curves", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(shapeBase)!;

    private static SKPath Built(Action<SKPathBuilder> trace)
    {
        using var builder = new SKPathBuilder();
        trace(builder);
        return builder.Detach();
    }

    private static SKPath Parsed(string svg, SKMatrix units, SKPathFillType fill)
    {
        SKPath path = SKPath.ParseSvgPathData(svg);
        path.Transform(units);
        path.FillType = fill;
        return path;
    }

    // How far two drawings' pixels differ, each on a fresh bitmap (Fill).
    private static long Drawn(Action<SKCanvas> first, Action<SKCanvas> second)
    {
        using SKBitmap a = Fill(first);
        using SKBitmap b = Fill(second);
        return Difference(a, b);
    }

    // A base's curves filled on a fresh bitmap, scaled up about its centre with a little perspective, as a face is drawn.
    private static SKBitmap Fill(Action<SKCanvas> draw)
    {
        var bitmap = new SKBitmap(new SKImageInfo(Size, Size, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(Ground);
        var plane = new SKMatrix(Size / 3f, 4, Size / 2f, -3, Size / 3f, Size / 2f, 0.0008f, 0.0005f, 1);
        canvas.Concat(in plane);
        draw(canvas);
        canvas.Flush();
        return bitmap;
    }

    // Whether two points' slices, or any between them, are shoved differently.
    private static bool Differ(OrbSlices slices, SKPoint from, SKPoint to)
    {
        int a = (int)Math.Floor(slices.Across(from));
        int b = (int)Math.Floor(slices.Across(to));
        return Enumerable.Range(Math.Min(a, b), Math.Abs(b - a) + 1).Select(slices.Shove).Distinct().Count() > 1;
    }

    private static int Brightness(SKBitmap bitmap)
    {
        using (bitmap)
        {
            int total = 0;
            for (int y = 0; y < Size; y++)
            {
                for (int x = 0; x < Size; x++)
                {
                    total += Brightness(bitmap.GetPixel(x, y));
                }
            }

            return total;
        }
    }

    private static int Brightness(SKColor color) => color.Red + color.Green + color.Blue;

    private static long Difference(SKBitmap a, SKBitmap b)
    {
        long total = 0;
        for (int y = 0; y < Size; y++)
        {
            for (int x = 0; x < Size; x++)
            {
                total += Math.Abs(Brightness(a.GetPixel(x, y)) - Brightness(b.GetPixel(x, y)));
            }
        }

        return total;
    }
}
