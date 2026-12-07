// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Frames;
using FluentAssertions;
using SkiaSharp;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The orb's stored motion on every OS: the embedded file is the bake of the approved orb's math; every keyframe uses the
/// same control points, so every route of the motion graph starts and ends on its keyframes and joins the next route
/// smoothly; the boot clips are lead-in, mark loops of 10 to 30 frames and jitter to start; the file reads back what was
/// written and refuses any other; and the orb's lines are drawn in batches.
/// </summary>
public sealed class OrbMotionTests
{
    private const double Stored = 1e-4;

    [Fact]
    public void TheEmbeddedMotionIsTheBakeOfTheApprovedOrb()
    {
        OrbMotion stored = OrbMotion.Stored;
        OrbMotion baked = OrbMotionBake.Bake();

        ShouldMatch(stored.Rig.ControlRest, baked.Rig.ControlRest);
        ShouldMatch(stored.Rig.KeyPoses, baked.Rig.KeyPoses);
        ShouldMatch(stored.Rig.KeyTangents, baked.Rig.KeyTangents);
        ShouldMatch(stored.Rig.RouteSeconds, baked.Rig.RouteSeconds);
        ShouldMatch(stored.Rig.RouteMids, baked.Rig.RouteMids);
        ShouldMatch(stored.Rig.RouteMidTangents, baked.Rig.RouteMidTangents);
        stored.Rig.Edges.ToArray().Should().Equal(baked.Rig.Edges.ToArray());
        ShouldMatch(stored.Opening.Shakes, baked.Opening.Shakes);
        for (int clip = 0; clip < OrbOpening.BootClips; clip++)
        {
            ShouldMatch(stored.Opening.Looks[clip], baked.Opening.Looks[clip]);
        }

        stored.Opening.JitterRoutes.Should().Be(baked.Opening.JitterRoutes);
        for (int route = 0; route < stored.Opening.JitterRoutes; route++)
        {
            ShouldMatch(stored.Opening.Jitter[route], baked.Opening.Jitter[route]);
            ShouldMatch(stored.Opening.Spin[route], baked.Opening.Spin[route]);
        }
    }

    [Fact]
    public void EveryRouteStartsAndEndsOnItsKeyframesAndJoinsTheNextSmoothly()
    {
        OrbRig rig = OrbMotion.Stored.Rig;
        int pose = rig.ControlRest.Length;
        double[] start = new double[pose];
        double[] end = new double[pose];
        rig.KeyPoses.Length.Should().Be(rig.KeyCount * pose, "every keyframe poses the same control points");

        for (int edge = 0; edge < rig.Edges.Length; edge++)
        {
            OrbEdge played = rig.Edges[edge];
            played.Routes.Should().BePositive();
            for (int route = 0; route < played.Routes; route++)
            {
                rig.Evaluate(edge, route, 0, start);
                rig.Evaluate(edge, route, rig.Seconds(edge, route), end);
                start.Should().Equal(Key(rig, played.From, pose), (a, b) => Math.Abs(a - b) < 1e-9, "a route starts on its keyframe");
                end.Should().Equal(Key(rig, played.To, pose), (a, b) => Math.Abs(a - b) < 1e-9, "a route ends on its keyframe");
                Velocity(rig, edge, route, 0).Should().Equal(Tangent(rig, played.From, pose), (a, b) => Math.Abs(a - b) < 1e-2, "every route leaves a keyframe along its one tangent");
                Velocity(rig, edge, route, rig.Seconds(edge, route)).Should().Equal(Tangent(rig, played.To, pose), (a, b) => Math.Abs(a - b) < 1e-2, "every route arrives along the keyframe's one tangent");
            }
        }
    }

    [Fact]
    public void TheBootIsThreeClipsAndTheMarkLoopsLastTenToThirtyFrames()
    {
        OrbRig rig = OrbMotion.Stored.Rig;
        int leadIn = rig.FindEdge(OrbClip.LeadIn);
        int loop = rig.FindEdge(OrbClip.Loop);
        int jitter = rig.FindEdge(OrbClip.JitterToStart);
        int mark = rig.Edges[leadIn].To;

        rig.Edges[loop].From.Should().Be(mark, "the loop starts on the mark keyframe");
        rig.Edges[loop].To.Should().Be(mark, "the loop returns to the mark keyframe");
        rig.Edges[jitter].From.Should().Be(mark);
        rig.FindEdge(OrbClip.Idle, rig.Edges[jitter].To).Should().BeGreaterThanOrEqualTo(0, "jitter to start ends on an idle keyframe");
        foreach (int edge in new[] { leadIn, loop, jitter })
        {
            rig.Edges[edge].Routes.Should().BeGreaterThan(1, "each boot clip has stored variations");
        }

        for (int route = 0; route < rig.Edges[loop].Routes; route++)
        {
            double frames = rig.Seconds(loop, route) * OrbOpening.FramesPerSecond;
            frames.Should().BeInRange(OrbMotionBake.LoopFramesMin - 1e-3, OrbMotionBake.LoopFramesMax + 1e-3, "Tim: \"Make the loop only say 10 to 30 frames\"");
        }
    }

    [Fact]
    public void TheIdleGraphHasTenKeyframesWithTenRoutesOfTenFramesBetweenEach()
    {
        OrbRig rig = OrbMotion.Stored.Rig;
        int idle = 0;
        for (int edge = 0; edge < rig.Edges.Length; edge++)
        {
            if (rig.Edges[edge].Clip != OrbClip.Idle)
            {
                continue;
            }

            idle++;
            rig.Edges[edge].Routes.Should().Be(10);
            for (int route = 0; route < rig.Edges[edge].Routes; route++)
            {
                (rig.Seconds(edge, route) * OrbOpening.FramesPerSecond).Should().BeApproximately(OrbMotionBake.IdleFrames, 1e-3, "Tim: \"10 RANDOM routs OF 10 FRAMS\"");
            }
        }

        idle.Should().Be(OrbMotionBake.IdleKeys);
    }

    [Fact]
    public void TheFileReadsBackWhatWasWrittenAndRefusesAnyOther()
    {
        byte[] bytes = OrbMotion.Stored.Write();

        OrbMotion.Read(bytes).Write().Should().Equal(bytes);

        byte[] other = (byte[])bytes.Clone();
        other[4]++;
        FluentActions.Invoking(() => OrbMotion.Read(other)).Should().Throw<InvalidDataException>().WithMessage("*not of this version*");
        FluentActions.Invoking(() => OrbMotion.Read(bytes[..^1])).Should().Throw<InvalidDataException>();
        FluentActions.Invoking(() => OrbMotion.Read([.. bytes, 0])).Should().Throw<InvalidDataException>().WithMessage("*past its end*");
    }

    [Fact]
    public void ARigWhosePartsDisagreeIsRefused()
    {
        OrbRig rig = OrbMotion.Stored.Rig;

        FluentActions.Invoking(() => OrbRig.Create(rig.ControlRest.ToArray(), rig.KeyPoses[..^1].ToArray(), rig.KeyTangents.ToArray(), rig.Edges.ToArray(), rig.RouteSeconds.ToArray(), rig.RouteMids.ToArray(), rig.RouteMidTangents.ToArray()))
            .Should().Throw<InvalidDataException>().WithMessage("*does not line up*");
    }

    [Fact]
    public void LinesAreDrawnInBatchesAndAFullFrameKeepsItsFirstLines()
    {
        OrbLines lines = OrbLines.Create(OrbLines.BatchLines + 2);
        lines.Add(new SKPoint(10, 10), new SKPoint(90, 10), 2, SKColors.White);
        for (int line = 0; line < OrbLines.BatchLines + 5; line++)
        {
            lines.Add(new SKPoint(10, 50), new SKPoint(10, 50), 1, SKColors.White);
        }

        lines.Count.Should().Be(OrbLines.BatchLines + 2, "a full frame takes no more lines");
        using SKSurface target = SKSurface.Create(new SKImageInfo(100, 100, SKColorType.Bgra8888, SKAlphaType.Premul));
        target.Canvas.Clear(SKColors.Black);
        using var paint = new SKPaint { BlendMode = SKBlendMode.Plus };
        lines.Draw(target.Canvas, paint);

        lines.Count.Should().Be(0, "drawing empties the frame's room");
        using SKImage image = target.Snapshot();
        using SKBitmap pixels = SKBitmap.FromImage(image);
        pixels.GetPixel(50, 10).Red.Should().BeGreaterThan(128, "the line is lit along its middle");
        pixels.GetPixel(50, 30).Should().Be(SKColors.Black, "nothing is drawn off the line");
    }

    private static void ShouldMatch(ReadOnlySpan<float> stored, ReadOnlySpan<float> baked)
    {
        stored.Length.Should().Be(baked.Length);
        for (int at = 0; at < stored.Length; at++)
        {
            ((double)stored[at]).Should().BeApproximately(baked[at], Stored, "value {0} is the bake's", at);
        }
    }

    private static void ShouldMatch(float[] stored, float[] baked) => ShouldMatch(stored.AsSpan(), baked.AsSpan());

    private static double[] Key(OrbRig rig, int key, int pose) => Array.ConvertAll(rig.KeyPoses.Slice(key * pose, pose).ToArray(), value => (double)value);

    private static double[] Tangent(OrbRig rig, int key, int pose) => Array.ConvertAll(rig.KeyTangents.Slice(key * pose, pose).ToArray(), value => (double)value);

    private static double[] Velocity(OrbRig rig, int edge, int route, double seconds)
    {
        const double Step = 1e-5;
        int pose = rig.ControlRest.Length;
        double end = rig.Seconds(edge, route);
        double from = Math.Clamp(seconds - Step, 0, end - (2 * Step));
        double[] before = new double[pose];
        double[] after = new double[pose];
        rig.Evaluate(edge, route, from, before);
        rig.Evaluate(edge, route, from + (2 * Step), after);
        return Enumerable.Range(0, pose).Select(at => (after[at] - before[at]) / (2 * Step)).ToArray();
    }
}
