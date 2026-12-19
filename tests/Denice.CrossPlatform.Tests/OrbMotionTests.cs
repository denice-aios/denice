// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Frames;
using FluentAssertions;
using SkiaSharp;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The orb's stored motion on every OS: the embedded file is the bake; both rigs follow one motion graph whose steps are
/// all 10 frames, the core rig with 192 primaries and 10 routes for each step and the shell rig with 64 primaries and 100
/// routes, each primary giving two calculated secondaries; every route starts and ends on its keyframes and joins the next
/// route smoothly; the boot clips are the lead-in's chain, the mark's loop and the jitter's chain into the idle ring of ten
/// keyframes; the file reads back what was written and refuses any other; and the orb's lines are drawn in batches. The
/// fog's lanes are part of the same bake and file.
/// </summary>
public sealed class OrbMotionTests
{
    private const double Stored = 1e-4;

    [Fact]
    public void TheEmbeddedMotionIsTheBake()
    {
        OrbMotion stored = OrbMotion.Stored;
        OrbMotion baked = OrbMotionBake.Bake();

        stored.Graph.KeyCount.Should().Be(baked.Graph.KeyCount);
        stored.Graph.Edges.ToArray().Should().Equal(baked.Graph.Edges.ToArray());
        stored.ShellGraph.Edges.ToArray().Should().Equal(baked.ShellGraph.Edges.ToArray());
        foreach ((OrbRig was, OrbRig bake) in new[] { (stored.Core, baked.Core), (stored.Shell, baked.Shell) })
        {
            was.Routes.Should().Be(bake.Routes);
            Farthest(was.PrimaryRest, bake.PrimaryRest).Should().BeLessThan(Stored);
            Farthest(was.KeyPoses, bake.KeyPoses).Should().BeLessThan(Stored);
            Farthest(was.KeyTangents, bake.KeyTangents).Should().BeLessThan(Stored);
            Farthest(Bows(was), Bows(bake)).Should().BeLessThan(Stored);
        }

        foreach ((OrbFogLanes was, OrbFogLanes bake) in new[] { (stored.Fog, baked.Fog) })
        {
            was.Lengths.ToArray().Should().Equal(bake.Lengths.ToArray(), "the fog's lanes are the bake's, knot for knot");
            was.Births.ToArray().Should().Equal(bake.Births.ToArray());
            was.Strays.ToArray().Should().Equal(bake.Strays.ToArray());
            Farthest(OrbPacked.Widened(was.Knots, was.Scale), OrbPacked.Widened(bake.Knots, bake.Scale)).Should().BeLessThan(Stored * 100);
            Farthest(was.Push, bake.Push).Should().BeLessThan(Stored);
        }

        Farthest(stored.Opening.Shakes, baked.Opening.Shakes).Should().BeLessThan(Stored);
        for (int clip = 0; clip < OrbOpening.Clips; clip++)
        {
            Farthest(stored.Opening.Looks[clip], baked.Opening.Looks[clip]).Should().BeLessThan(Stored);
        }

        for (int track = 0; track < OrbOpening.FigureTracks; track++)
        {
            Farthest(stored.Opening.Figure[track], baked.Opening.Figure[track]).Should().BeLessThan(Stored);
        }

        stored.Opening.JitterVariations.Should().Be(baked.Opening.JitterVariations);
        for (int variation = 0; variation < stored.Opening.JitterVariations; variation++)
        {
            Farthest(stored.Opening.Jitter[variation], baked.Opening.Jitter[variation]).Should().BeLessThan(Stored);
            Farthest(stored.Opening.Spin[variation], baked.Opening.Spin[variation]).Should().BeLessThan(Stored);
        }
    }

    [Fact]
    public void TheRigsHaveTheirCountsAndTheirCalculatedSecondaries()
    {
        OrbMotion motion = OrbMotion.Stored;

        motion.Core.PrimaryCount.Should().Be(192, "Tim: \"Yes, the 192 and 64 is much better.\"");
        motion.Core.Routes.Should().Be(10);
        motion.Shell.PrimaryCount.Should().Be(64);
        motion.Shell.Routes.Should().Be(100, "Tim: \"Shell of 100, yes that's okay.\"");
        foreach (OrbRig rig in new[] { motion.Core, motion.Shell })
        {
            rig.ControlRest.Length.Should().Be(rig.PrimaryRest.Length * (1 + OrbRig.SecondariesPerPrimary));
            rig.ControlRest[..rig.PrimaryRest.Length].ToArray().Should().Equal(rig.PrimaryRest.ToArray());
            double[] displacement = new double[rig.ControlRest.Length];
            rig.Evaluate(rig.Graph.FindEdge(OrbClip.Idle), 0, OrbGraph.KeySeconds / 3, displacement);
            double[] rest = Array.ConvertAll(rig.ControlRest.ToArray(), value => (double)value);
            for (int secondary = rig.PrimaryCount; secondary < rest.Length / 3; secondary++)
            {
                int primary = (secondary - rig.PrimaryCount) / OrbRig.SecondariesPerPrimary;
                Enumerable.Range(0, rig.PrimaryCount).Should().Contain(
                    other => other != primary && ThirdOfTheWay(rest, secondary, primary, other, 1e-4) && ThirdOfTheWay(displacement, secondary, primary, other, 1e-9),
                    "a secondary sits and moves two thirds with its primary and a third with a neighbour");
            }
        }
    }

    [Fact]
    public void EveryRouteStartsAndEndsOnItsKeyframesAndJoinsTheNextSmoothly()
    {
        OrbMotion motion = OrbMotion.Stored;
        foreach (OrbRig rig in new[] { motion.Core, motion.Shell })
        {
            int pose = rig.PrimaryRest.Length;
            double[] start = new double[rig.ControlRest.Length];
            double[] end = new double[rig.ControlRest.Length];
            for (int edge = 0; edge < rig.Graph.Edges.Length; edge++)
            {
                OrbEdge played = rig.Graph.Edges[edge];
                for (int route = 0; route < rig.Routes; route += Math.Max(1, rig.Routes / 10))
                {
                    rig.Evaluate(edge, route, 0, start);
                    rig.Evaluate(edge, route, OrbGraph.KeySeconds, end);
                    start[..pose].Should().Equal(Key(rig.KeyPoses, played.From, pose), (a, b) => Math.Abs(a - b) < 1e-6, "a route starts on its keyframe");
                    end[..pose].Should().Equal(Key(rig.KeyPoses, played.To, pose), (a, b) => Math.Abs(a - b) < 1e-6, "a route ends on its keyframe");
                    Velocity(rig, edge, route, 0).Should().Equal(Key(rig.KeyTangents, played.From, pose), (a, b) => Math.Abs(a - b) < 5e-2, "every route leaves a keyframe along its one tangent");
                    Velocity(rig, edge, route, OrbGraph.KeySeconds).Should().Equal(Key(rig.KeyTangents, played.To, pose), (a, b) => Math.Abs(a - b) < 5e-2, "every route arrives along the keyframe's one tangent");
                }
            }
        }
    }

    [Fact]
    public void TheRoutesBetweenAPairOfKeyframesDiffer()
    {
        OrbRig shell = OrbMotion.Stored.Shell;
        int idle = OrbMotion.Stored.ShellGraph.FindEdge(OrbClip.Idle);
        double[] first = new double[shell.ControlRest.Length];
        double[] other = new double[shell.ControlRest.Length];

        shell.Evaluate(idle, 0, OrbGraph.KeySeconds / 2, first);
        shell.Evaluate(idle, 1, OrbGraph.KeySeconds / 2, other);

        first.Zip(other, (a, b) => Math.Abs(a - b)).Max().Should().BeGreaterThan(0.05, "each route is its own random path between the same keyframes");
    }

    [Fact]
    public void TheBootIsThreeClipsIntoTheIdleRingOfTenKeyframes()
    {
        OrbGraph graph = OrbMotion.Stored.Graph;
        OrbEdge[] edges = graph.Edges.ToArray();
        int loop = graph.FindEdge(OrbClip.Loop);
        int mark = edges[loop].From;

        edges[loop].To.Should().Be(mark, "the loop returns to the mark keyframe");
        edges.Count(edge => edge.Clip == OrbClip.LeadIn).Should().Be(12, "the lead-in is 12 steps, frames 0 to 120");
        edges.Last(edge => edge.Clip == OrbClip.LeadIn).To.Should().Be(mark);
        edges.Count(edge => edge.Clip == OrbClip.JitterToStart).Should().Be(16, "the jitter to start is 16 steps, frames 120 to 280");
        edges.First(edge => edge.Clip == OrbClip.JitterToStart).From.Should().Be(mark);
        graph.FindEdge(OrbClip.Idle, edges.Last(edge => edge.Clip == OrbClip.JitterToStart).To).Should().BeGreaterThanOrEqualTo(0, "the jitter to start ends on an idle keyframe");
        OrbEdge[] idle = [.. edges.Where(edge => edge.Clip == OrbClip.Idle)];
        idle.Should().HaveCount(OrbMotionBake.IdleKeys);
        idle.Select(edge => edge.From).Should().OnlyHaveUniqueItems("the idle ring passes each of its keyframes once");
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
        OrbRig rig = OrbMotion.Stored.Core;

        OrbWide fewer = OrbWide.FromSteps(rig.StoredPoses.Steps[..^1].ToArray(), rig.StoredPoses.Scale);
        FluentActions.Invoking(() => OrbRig.Create(rig.Graph, rig.PrimaryRest.ToArray(), fewer, rig.StoredTangents, rig.Routes, rig.BowScales.ToArray(), rig.Bows.ToArray()))
            .Should().Throw<InvalidDataException>().WithMessage("*does not line up*");
        FluentActions.Invoking(() => OrbRig.Create(rig.Graph, rig.PrimaryRest.ToArray(), rig.StoredPoses, rig.StoredTangents, rig.Routes, rig.BowScales.ToArray(), rig.Bows[..^1].ToArray()))
            .Should().Throw<InvalidDataException>().WithMessage("*does not line up*");
        FluentActions.Invoking(() => OrbGraph.Create(1, [new OrbEdge(OrbClip.Idle, 0, 1)]))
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

    private static double Farthest(ReadOnlySpan<float> stored, ReadOnlySpan<float> baked)
    {
        stored.Length.Should().Be(baked.Length);
        double farthest = 0;
        for (int at = 0; at < stored.Length; at++)
        {
            farthest = Math.Max(farthest, Math.Abs(stored[at] - baked[at]));
        }

        return farthest;
    }

    private static double Farthest(float[] stored, float[] baked) => Farthest(stored.AsSpan(), baked.AsSpan());

    // Every route's bows in the orb's units: each 8-bit step times its route's size.
    private static float[] Bows(OrbRig rig)
    {
        int pose = rig.PrimaryRest.Length;
        ReadOnlySpan<sbyte> bows = rig.Bows;
        var values = new float[bows.Length];
        for (int at = 0; at < bows.Length; at++)
        {
            values[at] = bows[at] * rig.BowScales[at / pose];
        }

        return values;
    }

    private static bool ThirdOfTheWay(double[] values, int secondary, int primary, int other, double within) =>
        Enumerable.Range(0, 3).All(axis => Math.Abs(values[(secondary * 3) + axis] - (((2 * values[(primary * 3) + axis]) + values[(other * 3) + axis]) / 3)) < within);

    private static double[] Key(ReadOnlySpan<float> keys, int key, int pose) => Array.ConvertAll(keys.Slice(key * pose, pose).ToArray(), value => (double)value);

    private static double[] Velocity(OrbRig rig, int edge, int route, double seconds)
    {
        const double Step = 1e-5;
        int pose = rig.PrimaryRest.Length;
        double from = Math.Clamp(seconds - Step, 0, OrbGraph.KeySeconds - (2 * Step));
        double[] before = new double[rig.ControlRest.Length];
        double[] after = new double[rig.ControlRest.Length];
        rig.Evaluate(edge, route, from, before);
        rig.Evaluate(edge, route, from + (2 * Step), after);
        return Enumerable.Range(0, pose).Select(at => (after[at] - before[at]) / (2 * Step)).ToArray();
    }
}
