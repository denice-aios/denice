// Copyright (c) Denice.ai. All rights reserved.

using System.Numerics;
using Denice.Desktop.Frames;
using FluentAssertions;
using SkiaSharp;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The orb's take (on every OS): the core and fog layer and the shell layer each walk their own keyframes and are overlaid only when drawn; the walk is
/// the same every time; every other keyframe is shared with Degraded; the coin is the AAIE mark split into its parts; the
/// rig's field moves places many at a time exactly as one by one; and a fog ribbon is built in one pass exactly as in three.
/// </summary>
public sealed class OrbTakeTests
{
    private const double Frame = 1.0 / OrbOpening.FramesPerSecond;
    private const int Size = 400;

    // From when the coin shows: the mark is most of the way formed.
    private const double MarkShown = 1.2;

    [Fact]
    public void TheCoreAndFogLayer_AndTheShellLayer_WalkTheirOwnKeyframes_OverlaidOnlyWhenDrawn()
    {
        // Tim: "you know we have to be able to control the core and fog (like logo) with the shell doing it's spin and
        // work, right?  They must be overlayable."
        OrbMotion motion = OrbMotion.Stored;
        motion.ShellGraph.Should().NotBeSameAs(motion.Graph);
        int coreRing = motion.Graph.Edges.ToArray().Count(edge => edge.Clip == OrbClip.Idle);
        int shellRing = motion.ShellGraph.Edges.ToArray().Count(edge => edge.Clip == OrbClip.Idle);
        shellRing.Should().NotBe(coreRing, "the two rings are their own lengths, so together they repeat far less often");

        BootShow show = BootShow.Create();
        show.Ready(0, static () => true);
        var pairs = new HashSet<(int Core, int Shell)>();
        for (int frame = 0; frame < 3600; frame += OrbGraph.KeyFrames)
        {
            OrbPose pose = show.Advance((frame * Frame) + (Frame / 2));
            if (motion.Graph.Edges[pose.Edge].Clip == OrbClip.Idle)
            {
                pairs.Add((pose.Edge, pose.ShellEdge));
            }
        }

        pairs.Should().HaveCount(coreRing * shellRing / Gcd(coreRing, shellRing), "each pair of steps is overlaid, though neither layer stores the other's");
        motion.Write().Length.Should().BeLessThan(2_200_000, "each layer is stored once: the bytes are their sum, never their product");
    }

    [Fact]
    public void TheWalkIsTheSameEveryTime_AndEveryOtherKeyframeIsShared()
    {
        OrbPose[] once = [.. Walk()];
        OrbPose[] again = [.. Walk()];
        again.Should().Equal(once, "the stored motion plays the same every time");
        OrbMotionBake.Bake().Write().Should().Equal(OrbMotion.Stored.Write(), "the bake is the same every time, and is what is stored");
        OrbGraph.SharedEvery.Should().Be(2);
    }

    [Fact]
    public void TheCoin_IsTheMarkSplitIntoItsPartsAsCurveOutlines_GivenDepth_EachWithItsOwnTransparency()
    {
        // Tim: "we need the logo really split up into it's parts to provide a 3D (think coin) shape.  That way it can
        // rotate."
        using OrbCoin coin = OrbCoin.Load();
        IReadOnlyList<ShapeObject> parts = coin.Parts;
        parts.Should().HaveCountGreaterThanOrEqualTo(12, "the body, the spine, the crown, the five leaves and the five icons");
        parts.Should().AllSatisfy(part => part.Depth.Kind.Should().Be(ShapeDepthKind.Extrude));
        parts.Where(part => !string.Equals(part.Name, "coin-body", StringComparison.Ordinal)).Should().AllSatisfy(part => part.Base.Kind.Should().Be(ShapeKind.Symbol, "each part is its curve outlines, with their holes"));
        parts.Should().AllSatisfy(part => part.Material.Opacity.Should().BeInRange(0, 1));
        parts.Select(part => part.Material.Kind).Distinct().Should().Contain([ShapeMaterialKind.Glow, ShapeMaterialKind.Solid]);
    }

    [Fact]
    public void TheCoinTurnsByItsOwnTurnAlone_BackAtItsStartAngleFromTheEndOfItsTurnToTheThump_WithTheSteadyTurnRunning()
    {
        // Tim: "I still don't know why the logo does more than 2 full turns thogh (it does 2 + a touch more, find out why and
        // fix it)."
        using OrbScene scene = OrbScene.Create((width, height) => SKSurface.Create(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul)));
        using var nothing = new SKNoDrawCanvas(Size, Size);
        BootShow show = BootShow.Create();
        show.FollowMotion(reduced: false);
        show.Ready(0.3, static () => true);
        double thump = show.JitterAt;
        double turnsFrom = thump - BootShow.CoinStillSeconds - BootShow.CoinTurnSeconds;
        var angles = new List<(double Seconds, double Angle)>();
        for (int frame = 0; frame * Frame < thump; frame++)
        {
            OrbPose pose = show.Advance(frame * Frame);
            scene.Draw(nothing, frame * Frame, SKRect.Create(Size, Size), pose);
            Matrix4x4 coin = scene.CoinPlaced;
            angles.Add((frame * Frame, Math.Atan2(-coin.M13, coin.M11)));
        }

        angles.Where(at => at.Seconds >= MarkShown && at.Seconds <= turnsFrom).Should()
            .AllSatisfy(at => at.Angle.Should().BeApproximately(0, 1e-5, "still at its start angle before its turn, though the core turns"));
        angles.Where(at => at.Seconds >= thump - BootShow.CoinStillSeconds).Should().HaveCountGreaterThan(10)
            .And.AllSatisfy(at => at.Angle.Should().BeApproximately(0, 1e-4, "back at its start angle and still until the thump"));
        angles.First(at => at.Seconds >= turnsFrom + (BootShow.CoinTurnSeconds / 2)).Angle.Should().Match(angle => Math.Abs(Math.Abs(angle) - Math.PI) < 0.06, "on its back halfway");
    }

    [Fact]
    public void TheParticlesGatheringOntoTheCoin_AreTurnedAsTheCoinIs_NeverByTheCoresSteadyTurn()
    {
        // The mark's points are placed in the coin's own frame: turned by the coin's turn alone, as the coin is.
        using OrbScene scene = OrbScene.Create((width, height) => SKSurface.Create(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul)));
        using var nothing = new SKNoDrawCanvas(Size, Size);
        OrbBody unturned = OrbBody.Create(OrbParticles.Create(), OrbMotion.Stored);
        using OrbFigure aaie = OrbFigure.CreateAaie();
        BootShow show = BootShow.Create();
        show.FollowMotion(reduced: false);
        show.Ready(0.3, static () => true);
        var checkedAngles = new List<double>();
        for (int frame = 0; frame * Frame < show.JitterAt; frame++)
        {
            OrbPose pose = show.Advance(frame * Frame);
            scene.Draw(nothing, frame * Frame, SKRect.Create(Size, Size), pose);
            if (pose.Look.Morph < 1)
            {
                continue;
            }

            Matrix4x4.Decompose(scene.CoinPlaced, out _, out Quaternion coinTurn, out _).Should().BeTrue();
            unturned.Move(pose);
            unturned.Place(1, Matrix4x4.Identity, new FigurePlace(aaie, 0, 0));
            ReadOnlySpan<double> rest = unturned.Core;
            ReadOnlySpan<double> placed = scene.CorePoints;
            for (int at = 0; at < placed.Length; at += 3)
            {
                Vector3 expected = Vector3.Transform(new Vector3((float)rest[at], (float)rest[at + 1], (float)rest[at + 2]), coinTurn);
                (new Vector3((float)placed[at], (float)placed[at + 1], (float)placed[at + 2]) - expected).Length().Should().BeLessThan(1e-3f, $"point {at / 3} at {frame * Frame:0.000} s lies where the coin's turn puts it");
            }

            checkedAngles.Add(Math.Atan2(-scene.CoinPlaced.M13, scene.CoinPlaced.M11));
        }

        checkedAngles.Should().HaveCountGreaterThan(60, "the formed mark was checked through the coin's turn");
        checkedAngles.Should().Contain(angle => Math.Abs(Math.Abs(angle) - (Math.PI / 2)) < 0.1, "including side on");
    }

    [Fact]
    public void TheFieldMovesPlacesManyAtATimeExactlyAsOneByOne()
    {
        // The field's blend of a place's eight lattice corners, done many places at a time, gives the same floats as the
        // blend done one place at a time; on places inside the lattice, on its nodes and edges, and past it on every side.
        const double Reach = OrbParticles.CrustRadius + 2;
        OrbRig rig = OrbMotion.Stored.Core;
        OrbRigField field = OrbRigField.Create(rig, Reach);
        double[] displacement = [.. Enumerable.Range(0, rig.ControlRest.Length).Select(at => Math.Sin(at * 0.731) * 0.9)];
        field.Take(displacement);
        const int Count = 1003;
        float[] x = new float[Count];
        float[] y = new float[Count];
        float[] z = new float[Count];
        for (int at = 0; at < Count; at++)
        {
            x[at] = (float)(Reach * 1.3 * Math.Sin(at * 1.618));
            y[at] = (float)(Reach * 1.3 * Math.Cos(at * 2.414));
            z[at] = (float)(Reach * 1.3 * Math.Sin((at * 0.577) + 1));
        }

        for (int at = 0; at < 9; at++)
        {
            x[at] = y[at] = z[at] = (float)(-Reach + (2 * Reach * at / 8));
        }

        foreach (float share in new[] { 1f, 0.35f })
        {
            float[] mx = [.. x];
            float[] my = [.. y];
            float[] mz = [.. z];
            field.Move(mx, my, mz, share);
            float[] ox = [.. x];
            float[] oy = [.. y];
            float[] oz = [.. z];
            MoveOneByOne(field.Lattice, Reach, ox, oy, oz, share);

            mx.Should().Equal(ox, "x is the same float");
            my.Should().Equal(oy, "y is the same float");
            mz.Should().Equal(oz, "z is the same float");
            mx.Should().NotEqual(x, "the field moved the places");
        }
    }

    [Fact]
    public void AFogRibbonIsBuiltInOnePassExactlyAsInThree()
    {
        // Each ribbon's places chosen, given their widths and light, and built into its strip, cut at a Degraded jerk's
        // slices, all in one pass, gives the same strips, places, widths and colours, packed into the same batches, as the
        // three passes it was first written as: on the stored fog, every place drawn or only what shows, with and without a jerk.
        const int Places = OrbFog.Places;
        OrbFog fog = OrbFog.Create(OrbMotion.Stored);
        fog.MoveToTick(10 * OrbOpening.FramesPerSecond, faster: false);
        OrbScene.FogPlaces places = FixedScene(fog);
        var centre = new SKPoint(280, 280);
        var still = new OrbSlices(null, centre, 9);
        OrbSlices jerked = new OrbSlices(OrbJerk.Of(new OrbDegradedLook(1, 3, 0.2), 1), centre, 9).Worked(new SKPoint[512], 560);
        foreach ((OrbSlices slices, double amber) in new[] { (still, 0.0), (jerked, 1.0) })
        {
            int[] drawnPlaces = new int[2];
            foreach (bool leaveOut in new[] { true, false })
            {
                var look = new OrbScene.RibbonLook(0.9, 1.3, amber, 0.05f, leaveOut);
                OrbLines merged = OrbLines.Create(fog.MostAlive * 64, Places);
                var strips = new List<Strip>();
                for (int particle = 0; particle < fog.Count; particle++)
                {
                    double light = 0.45 * (0.05 + (0.95 * ((particle * 0.618) % 1))) * (fog.Stray(particle) ? 1.25 : 1);
                    OrbScene.AddRibbon(merged, slices, places, look, particle * Places, fog.Age(particle), fog.Id(particle), light);
                    AddInThreePasses(strips, fog, particle, places, slices, look, light);
                }

                string scene = $"{(slices.Cutting ? "a jerk" : "no jerk")}, {(leaveOut ? "only what shows" : "every place")}";
                OrbLines.Gathering[] expected = Packed(strips);
                OrbLines.Gathering[] gathered = merged.Gathered();
                gathered.Should().HaveCount(expected.Length, $"the same batches with {scene}");
                for (int batch = 0; batch < expected.Length; batch++)
                {
                    gathered[batch].Positions.Should().Equal(expected[batch].Positions, $"each strip's places and widths are the same floats with {scene}");
                    gathered[batch].Colors.Should().Equal(expected[batch].Colors, $"each place's light is the same with {scene}");
                    gathered[batch].Indices.Should().Equal(expected[batch].Indices, $"the strips are the same with {scene}");
                }

                if (slices.Cutting)
                {
                    strips.Should().HaveCountGreaterThan(fog.Count, "the jerk cuts ribbons at its slices");
                }

                drawnPlaces[leaveOut ? 0 : 1] = strips.Sum(strip => strip.Positions.Length / 2);
            }

            drawnPlaces[0].Should().BeLessThan(drawnPlaces[1], "places that do not show are left out");
        }
    }

    // The stored fog in a fixed scene: each place shown a little turned and sized into a 560-point square, with its depth and the heart.
    internal static OrbScene.FogPlaces FixedScene(OrbFog fog)
    {
        const int Places = OrbFog.Places;
        int count = fog.Count * Places;
        var places = new OrbScene.FogPlaces(new float[count], new float[count], new float[count], new float[count], new float[count], new float[count], new float[count], new float[count]);
        for (int particle = 0; particle < fog.Count; particle++)
        {
            int from = particle * Places;
            fog.Trail(particle, places.X.AsSpan(from, Places), places.Y.AsSpan(from, Places), places.Z.AsSpan(from, Places), places.Widths.AsSpan(from, Places));
        }

        for (int at = 0; at < count; at++)
        {
            places.PlaceX[at] = 280 + (places.X[at] * 9) + (places.Z[at] * 0.7f);
            places.PlaceY[at] = 280 - (places.Y[at] * 9);
            places.Front[at] = Math.Clamp((places.Z[at] / 56) + 0.5f, 0, 1);
            places.Near[at] = 0.8f * Math.Max(0, 1 - (MathF.Sqrt((places.X[at] * places.X[at]) + (places.Y[at] * places.Y[at]) + (places.Z[at] * places.Z[at])) / 6));
        }

        return places;
    }

    private static IEnumerable<OrbPose> Walk()
    {
        BootShow show = BootShow.Create();
        show.Ready(1, static () => true);
        for (int frame = 0; frame < 900; frame++)
        {
            yield return show.Advance(frame * Frame, anyDown: frame is > 400 and < 500);
        }
    }

    // The field's blend one place at a time, as it was first written: each of the eight corners in turn.
    private static void MoveOneByOne(ReadOnlySpan<double> lattice, double reach, Span<float> x, Span<float> y, Span<float> z, float share)
    {
        const int Nodes = 9;
        double scale = (Nodes - 1) / (2 * reach);
        for (int at = 0; at < x.Length; at++)
        {
            double gx = Math.Clamp((x[at] + reach) * scale, 0, Nodes - 1.001);
            double gy = Math.Clamp((y[at] + reach) * scale, 0, Nodes - 1.001);
            double gz = Math.Clamp((z[at] + reach) * scale, 0, Nodes - 1.001);
            int ix = (int)gx;
            int iy = (int)gy;
            int iz = (int)gz;
            double fx = gx - ix;
            double fy = gy - iy;
            double fz = gz - iz;
            double dx = 0;
            double dy = 0;
            double dz = 0;
            for (int corner = 0; corner < 8; corner++)
            {
                int cx = corner >> 2;
                int cy = (corner >> 1) & 1;
                int cz = corner & 1;
                double w = (cx == 1 ? fx : 1 - fx) * (cy == 1 ? fy : 1 - fy) * (cz == 1 ? fz : 1 - fz);
                int node = ((((ix + cx) * Nodes) + iy + cy) * Nodes) + iz + cz;
                dx += w * lattice[node * 3];
                dy += w * lattice[(node * 3) + 1];
                dz += w * lattice[(node * 3) + 2];
            }

            x[at] += (float)(dx * share);
            y[at] += (float)(dy * share);
            z[at] += (float)(dz * share);
        }
    }

    private static int Gcd(int a, int b) => b == 0 ? a : Gcd(b, a % b);

    // A fog ribbon as it was first written, in three passes: the places it is drawn through chosen, then their widths and
    // light worked out, then its strip built, cut at a jerk's slices.
    private static void AddInThreePasses(List<Strip> strips, OrbFog fog, int particle, OrbScene.FogPlaces places, in OrbSlices slices, in OrbScene.RibbonLook look, double light)
    {
        const double HeartWider = 1.4;
        const double HeartBrighter = 0.4;
        var blue = new SKColor(76, 168, 232);
        int from = particle * OrbFog.Places;
        int id = fog.Id(particle);

        int[] kept = KeptInOwnPass(fog, particle, places, look, light * look.Brightest);
        int kepts = kept.Length;

        // The second pass: their widths and light.
        SKPoint[] shown = new SKPoint[kepts];
        float[] widths = new float[kepts];
        SKColor[] colors = new SKColor[kepts];
        for (int k = 0; k < kepts; k++)
        {
            int m = kept[k];
            int at = from + m;
            int behind = fog.FramesBehind(particle, m);
            double front = places.Front[at];
            double near = places.Near[at];
            shown[k] = new SKPoint(places.PlaceX[at], places.PlaceY[at]);
            widths[k] = (float)(look.HalfWidth * places.Widths[at] * (0.65 + (0.5 * front)) * Taper(behind) * (1 + (HeartWider * near)));
            colors[k] = OrbAmber.Of(id, blue, light * Fade(behind) * (0.5 + (0.5 * front)) * (1 + (HeartBrighter * near * near)), look.Amber);
        }

        // Its strip, cut at the jerk's slices.
        if (kepts >= 2)
        {
            AddCutInOwnPass(strips, shown, widths, colors, slices);
        }
    }

    // The first pass: the places a ribbon is drawn through.
    private static int[] KeptInOwnPass(OrbFog fog, int particle, OrbScene.FogPlaces places, in OrbScene.RibbonLook look, double peak)
    {
        const double Faint = 1.0 / 255;
        int count = OrbFog.Places;
        while (look.LeaveOut && count > 1 && peak * Fade(fog.FramesBehind(particle, count - 1)) < Faint)
        {
            count--;
        }

        int[] kept = new int[OrbFog.Places];
        int kepts;
        int from = particle * OrbFog.Places;
        if (!look.LeaveOut || count <= 2)
        {
            kepts = count;
            for (int place = 0; place < count; place++)
            {
                kept[place] = place;
            }
        }
        else
        {
            Vector3[] raw = new Vector3[count];
            float[] rawWidths = new float[count];
            for (int m = 0; m < count; m++)
            {
                raw[m] = new Vector3(places.X[from + m], places.Y[from + m], places.Z[from + m]);
                rawWidths[m] = places.Widths[from + m];
            }

            kepts = 0;
            kept[kepts++] = 0;
            var run = new OrbRibbonRun(raw[0], raw[1], rawWidths[0], look.Tolerance);
            for (int place = 2; place < count; place++)
            {
                if (!run.Takes(raw[place], rawWidths[place]))
                {
                    kept[kepts++] = place - 1;
                    run = new OrbRibbonRun(raw[place - 1], raw[place], rawWidths[place - 1], look.Tolerance);
                }
            }

            kept[kepts++] = count - 1;
        }

        return kept[..kepts];
    }

    // The third pass: the strip built, cut at a jerk's slices.
    private static void AddCutInOwnPass(List<Strip> strips, SKPoint[] shown, float[] widths, SKColor[] colors, in OrbSlices slices)
    {
        if (!slices.Cutting)
        {
            strips.Add(Strip.Through(shown, widths, colors));
            return;
        }

        var piece = new List<(SKPoint Place, float Width, SKColor Color)>();
        double across = slices.Across(shown[0]);
        int slice = (int)Math.Floor(across);
        piece.Add((slices.Shoved(shown[0], slice), widths[0], colors[0]));
        for (int at = 1; at < shown.Length; at++)
        {
            double next = slices.Across(shown[at]);
            int to = (int)Math.Floor(next);
            while (slice != to)
            {
                int step = to > slice ? 1 : -1;
                if (slices.Shove(slice) != slices.Shove(slice + step))
                {
                    float t = (float)(((step > 0 ? slice + 1 : slice) - across) / (next - across));
                    SKPoint edge = shown[at - 1] + new SKPoint((shown[at].X - shown[at - 1].X) * t, (shown[at].Y - shown[at - 1].Y) * t);
                    float width = widths[at - 1] + ((widths[at] - widths[at - 1]) * t);
                    SKColor color = Mix(colors[at - 1], colors[at], t);
                    piece.Add((slices.Shoved(edge, slice), width, color));
                    AddPiece(strips, piece);
                    piece.Clear();
                    piece.Add((slices.Shoved(edge, slice + step), width, color));
                }

                slice += step;
            }

            across = next;
            piece.Add((slices.Shoved(shown[at], slice), widths[at], colors[at]));
        }

        AddPiece(strips, piece);
    }

    private static void AddPiece(List<Strip> strips, List<(SKPoint Place, float Width, SKColor Color)> piece)
    {
        if (piece.Count >= 2)
        {
            strips.Add(Strip.Through([.. piece.Select(at => at.Place)], [.. piece.Select(at => at.Width)], [.. piece.Select(at => at.Color)]));
        }
    }

    private static SKColor Mix(SKColor from, SKColor to, float t) => new(
        (byte)(from.Red + ((to.Red - from.Red) * t)),
        (byte)(from.Green + ((to.Green - from.Green) * t)),
        (byte)(from.Blue + ((to.Blue - from.Blue) * t)),
        (byte)(from.Alpha + ((to.Alpha - from.Alpha) * t)));

    // The scene's light fading and width narrowing along a ribbon, by the frames behind its head.
    private static double Fade(int frames) => Math.Pow(1 - (Math.Min(frames, OrbFlow.Trail - 1) / (double)(OrbFlow.Trail - 1)), 1.4);

    private static double Taper(int frames) => 1 - (0.5 * Math.Min(frames, OrbFlow.Trail - 1) / (OrbFlow.Trail - 1));

    // The strips packed into batches as they were first written: a batch is filled until the next strip does not fit, and
    // each strip's segments are quads from edge to edge.
    private static OrbLines.Gathering[] Packed(List<Strip> strips)
    {
        var batches = new List<(List<SKPoint> Positions, List<SKColor> Colors, List<ushort> Indices)>();
        foreach (Strip strip in strips)
        {
            if (batches.Count == 0 || batches[^1].Positions.Count + strip.Positions.Length > OrbLines.BatchVertices)
            {
                batches.Add(([], [], []));
            }

            (List<SKPoint> positions, List<SKColor> colors, List<ushort> indices) = batches[^1];
            int first = positions.Count;
            positions.AddRange(strip.Positions);
            colors.AddRange(strip.Colors);
            for (int v = first; v + 2 < positions.Count; v += 2)
            {
                indices.AddRange([(ushort)v, (ushort)(v + 1), (ushort)(v + 2), (ushort)(v + 1), (ushort)(v + 3), (ushort)(v + 2)]);
            }
        }

        return [.. batches.Select(batch => new OrbLines.Gathering([.. batch.Positions], [.. batch.Colors], [.. batch.Indices]))];
    }

    // A strip as it was first built: each place widened across the way from the place before to the place after.
    private sealed record Strip(SKPoint[] Positions, SKColor[] Colors)
    {
        internal static Strip Through(SKPoint[] places, float[] halfWidths, SKColor[] colors)
        {
            int count = places.Length;
            SKPoint[] positions = new SKPoint[count * 2];
            SKColor[] edgeColors = new SKColor[count * 2];
            for (int place = 0; place < count; place++)
            {
                SKPoint before = places[Math.Max(0, place - 1)];
                SKPoint after = places[Math.Min(count - 1, place + 1)];
                float dx = after.X - before.X;
                float dy = after.Y - before.Y;
                float length = MathF.Sqrt((dx * dx) + (dy * dy));
                float scale = length > 0 ? halfWidths[place] / length : 0;
                var normal = new SKPoint(-dy * scale, dx * scale);
                positions[place * 2] = places[place] - normal;
                positions[(place * 2) + 1] = places[place] + normal;
                edgeColors[place * 2] = colors[place];
                edgeColors[(place * 2) + 1] = colors[place];
            }

            return new Strip(positions, edgeColors);
        }
    }
}
