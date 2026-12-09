// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Frames;
using FluentAssertions;
using SkiaSharp;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The fog inside the keyframes on every OS: its stream paths are baked from the flow's seed, the same every time; every
/// stream leaves the very centre and ends at the crust, its way 2½ to 4½ seconds long; the fog is placed from the pose
/// alone, so the same pose draws the same fog however the frames before it went; its pose repeats at every turn of the
/// idle ring; at each keyframe every particle has moved one slot out and the one behind has taken its place, and the
/// particles that reach the crust are the ones it takes in; the fog rig moves the streams, but not where they leave the
/// core; and Degraded's amber reaches the fog only from a shared keyframe.
/// </summary>
public sealed class OrbFogTests
{
    private const int Ring = OrbMotionBake.IdleKeys * OrbGraph.KeyFrames;
    private static readonly SKRect Slot = SKRect.Create(10, 10, 280, 280);

    [Fact]
    public void TheStreamsAreBakedTheSameFromTheSeed()
    {
        OrbStreams first = OrbStreamBake.Bake(faster: false);
        OrbStreams again = OrbStreamBake.Bake(faster: false);

        again.Streams.ToArray().Should().Equal(first.Streams.ToArray());
        again.Points.ToArray().Should().Equal(first.Points.ToArray());
        OrbMotion.Stored.Fog.Steady.Points.ToArray().Should().Equal(first.Points.ToArray(), "the embedded streams are the bake");
    }

    [Fact]
    public void EveryStreamLeavesTheVeryCentreAndEndsAtTheCrust()
    {
        foreach (OrbStreams streams in new[] { OrbMotion.Stored.Fog.Steady, OrbMotion.Stored.Fog.Faster })
        {
            streams.Count.Should().Be(OrbStreamBake.StreamCount);
            for (int stream = 0; stream < streams.Count; stream++)
            {
                Radius(streams, stream, 0).Should().BeInRange(0.15, 1.05, "every stream is born at the very centre (the feeding heart)");
                Radius(streams, stream, streams.Last(stream)).Should().BeGreaterThanOrEqualTo(OrbFlow.Taken - 0.01, "and is taken in at the crust");
                (streams.Slots(stream) * OrbGraph.KeySeconds).Should().BeInRange(2.4, 4.8, "core to crust takes about 2.5 to 4.5 seconds");
            }
        }
    }

    [Fact]
    public void TheSamePoseDrawsTheSameFogHoweverTheFramesBeforeItWent()
    {
        OrbGraph graph = OrbMotion.Stored.Graph;
        using OrbScene everyFrame = Scene();
        using OrbScene lastFrame = Scene();
        for (int frame = 0; frame < 2 * Ring; frame += 7)
        {
            using SKBitmap drawn = Draw(everyFrame, frame * OrbIdleRing.Frame, OrbIdleRing.Pose(graph, frame, route: frame % 3));
        }

        OrbPose pose = OrbIdleRing.Pose(graph, (2 * Ring) + 13, route: 2);
        using SKBitmap drawnAfterMany = Draw(everyFrame, ((2 * Ring) + 13) * OrbIdleRing.Frame, pose);
        using SKBitmap drawnOnce = Draw(lastFrame, ((2 * Ring) + 13) * OrbIdleRing.Frame, pose);

        drawnOnce.Pixels.Should().Equal(drawnAfterMany.Pixels, "the fog and the crust come from the stored motion, the pose and the frame clock alone");
    }

    [Fact]
    public void TheFogsPoseRepeatsAtEveryTurnOfTheIdleRing()
    {
        OrbGraph graph = OrbMotion.Stored.Graph;
        OrbFogPlay fog = OrbFogPlay.Create(OrbMotion.Stored.Fog);
        foreach (int frame in new[] { 0, 3, 10, 47, 95 })
        {
            double[] first = Ribbons(fog, OrbIdleRing.Pose(graph, frame, route: 1));
            double drive = fog.Drive();
            double[] next = Ribbons(fog, OrbIdleRing.Pose(graph, frame + Ring, route: 1));

            next.Should().Equal(first, "the ring's keyframes pose the fog the same each turn");
            fog.Drive().Should().Be(drive, "and the heart pushes the same");
        }
    }

    [Fact]
    public void AtEachKeyframeEveryParticleMovesOneSlotOutAndTheOneBehindTakesItsPlace()
    {
        OrbGraph graph = OrbMotion.Stored.Graph;
        OrbFogPlay fog = OrbFogPlay.Create(OrbMotion.Stored.Fog);
        for (int key = 20; key < 32; key++)
        {
            fog.Move(OrbIdleRing.Pose(graph, key * OrbGraph.KeyFrames));
            HashSet<OnStream> before = Particles(fog);
            int landing = before.Count(particle => particle.Point == fog.Streams.Last(particle.Stream) - OrbStreams.PointsPerSlot);
            fog.Move(OrbIdleRing.Pose(graph, (key + 1) * OrbGraph.KeyFrames));
            HashSet<OnStream> after = Particles(fog);

            int born = Enumerable.Range(0, fog.Streams.Count).Count(stream => fog.Streams.Carries(stream, OrbFogPlay.Label(key + 1)));
            int landed = Enumerable.Range(0, fog.Streams.Count).Count(stream => fog.Lands(stream, key + 1));
            IEnumerable<OnStream> movedOn = before.Select(p => p with { Point = p.Point + OrbStreams.PointsPerSlot }).Where(p => p.Point < fog.Streams.Last(p.Stream));
            after.Should().BeEquivalentTo(movedOn.Concat(after.Where(p => p.Point == 0)), "every particle moved one slot out");
            after.Count(p => p.Point == 0).Should().Be(born, "the streams whose label the keyframe has take a new particle at the core");
            landed.Should().Be(landing, "the particles in their last slot are the ones the crust takes in");
            fog.Count.Should().Be(before.Count + born - landed);
        }
    }

    [Fact]
    public void TheFogRigMovesTheStreamsButNotWhereTheyLeaveTheCore()
    {
        OrbGraph graph = OrbMotion.Stored.Graph;
        OrbFogPlay fog = OrbFogPlay.Create(OrbMotion.Stored.Fog);
        double[] still = Ribbons(fog, OrbIdleRing.Pose(graph, 45) with { Edge = -1 });
        double[] moved = Ribbons(fog, OrbIdleRing.Pose(graph, 45));
        double farthest = 0;
        for (int at = 0; at < still.Length; at += OrbFogPlay.RibbonValues)
        {
            double shift = Math.Sqrt(Enumerable.Range(0, 3).Sum(axis => Math.Pow(moved[at + axis] - still[at + axis], 2)));
            double radius = Math.Sqrt(Enumerable.Range(0, 3).Sum(axis => Math.Pow(still[at + axis], 2)));
            shift.Should().BeLessThanOrEqualTo(0.05 + (radius / OrbParticles.CrustRadius), "the rig moves a stream more toward the crust");
            farthest = Math.Max(farthest, shift);
        }

        farthest.Should().BeGreaterThan(0.05, "the fog rig's keyframes and routes move the fog");
    }

    [Fact]
    public void DegradedReachesTheFogOnlyFromASharedKeyframe()
    {
        OrbGraph graph = OrbMotion.Stored.Graph;
        using OrbScene scene = Scene();
        OrbDegraded degraded = OrbDegraded.Create();
        var amber = new int[60];
        for (int frame = 0; frame < amber.Length; frame++)
        {
            OrbPose pose = OrbIdleRing.Pose(graph, frame);
            pose = pose with { Degraded = degraded.Next(pose, frame * OrbIdleRing.Frame, anyDown: frame >= 5) };
            using SKBitmap drawn = Draw(scene, frame * OrbIdleRing.Frame, pose);
            amber[frame] = Amber(drawn);
        }

        amber[..21].Should().AllSatisfy(count => count.Should().Be(0), "Degraded waits for the shared keyframe at frame 20, and goes in from the normal colour");
        amber[35..].Should().AllSatisfy(count => count.Should().BeGreaterThan(200), "then the fog turns amber");
    }

    private static double Radius(OrbStreams streams, int stream, int point)
    {
        Span<double> place = stackalloc double[OrbStreams.PointValues];
        streams.Read(stream, point, place);
        return Math.Sqrt((place[0] * place[0]) + (place[1] * place[1]) + (place[2] * place[2]));
    }

    private static double[] Ribbons(OrbFogPlay fog, in OrbPose pose)
    {
        fog.Move(pose);
        double[] ribbons = new double[fog.Count * OrbFogPlay.RibbonPlaces * OrbFogPlay.RibbonValues];
        for (int particle = 0; particle < fog.Count; particle++)
        {
            fog.Ribbon(particle, ribbons.AsSpan(particle * OrbFogPlay.RibbonPlaces * OrbFogPlay.RibbonValues, OrbFogPlay.RibbonPlaces * OrbFogPlay.RibbonValues));
        }

        return ribbons;
    }

    // At a keyframe every particle stands on a stored point of its stream.
    private static HashSet<OnStream> Particles(OrbFogPlay fog) =>
        [.. Enumerable.Range(0, fog.Count).Select(particle => new OnStream(fog.Stream(particle), (int)Math.Round(fog.Head(particle))))];

    private static OrbScene Scene() =>
        OrbScene.Create((width, height) => SKSurface.Create(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul)));

    private static SKBitmap Draw(OrbScene scene, double seconds, in OrbPose pose)
    {
        using SKSurface surface = SKSurface.Create(new SKImageInfo(300, 300, SKColorType.Bgra8888, SKAlphaType.Premul));
        surface.Canvas.Clear(SKColors.Black);
        scene.Draw(surface.Canvas, seconds, Slot, pose);
        using SKImage image = surface.Snapshot();
        return SKBitmap.FromImage(image);
    }

    // The fog's pixels that are amber: a tenth to a quarter of the slot's width out from its centre.
    private static int Amber(SKBitmap pixels)
    {
        int count = 0;
        for (int y = 0; y < pixels.Height; y++)
        {
            for (int x = 0; x < pixels.Width; x++)
            {
                double away = Math.Sqrt(Math.Pow(x - Slot.MidX, 2) + Math.Pow(y - Slot.MidY, 2)) / Slot.Width;
                SKColor c = pixels.GetPixel(x, y);
                count += away is >= 0.1 and < 0.25 && c.Red > c.Blue + 20 ? 1 : 0;
            }
        }

        return count;
    }

    /// <summary>A particle at a keyframe: its stream and the point its head is on.</summary>
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    private readonly record struct OnStream(int Stream, int Point);
}
