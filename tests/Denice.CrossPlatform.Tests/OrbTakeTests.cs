// Copyright (c) Denice.ai. All rights reserved.

using System.Numerics;
using Denice.Desktop.Frames;
using FluentAssertions;
using SkiaSharp;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The orb's take (on every OS): the core and fog layer and the shell layer each walk their own keyframes and are overlaid only when drawn; the walk is
/// the same every time; every other keyframe is shared with Degraded; the coin is the AAIE mark split into its parts; and the
/// rig's field moves places many at a time exactly as one by one.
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
        show.Ready(0);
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
        IReadOnlyList<ShapeObject> parts = OrbCoin.Aaie.Parts;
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
        show.Ready(0.3);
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
        OrbBody unturned = OrbBody.Create(OrbParticles.Create(), OrbMark.Aaie, OrbMotion.Stored);
        BootShow show = BootShow.Create();
        show.FollowMotion(reduced: false);
        show.Ready(0.3);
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
            unturned.Place(1, Matrix4x4.Identity, Matrix4x4.Identity);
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

    private static IEnumerable<OrbPose> Walk()
    {
        BootShow show = BootShow.Create();
        show.Ready(1);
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
}
