// Copyright (c) Denice.ai. All rights reserved.

using System.Numerics;
using Denice.Desktop.Frames;
using Denice.TestHelpers;
using FluentAssertions;
using SkiaSharp;
using Xunit;
using Xunit.Abstractions;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The planet orb draws only what shows (on every OS): a fog ribbon is drawn through its corners and the ends of its
/// straight runs, never farther than the tolerance from a place it leaves out; the places chosen at a tick are the same
/// however the frames before it went; an idle frame hands Skia a third of the vertices or fewer; a Degraded jerk still
/// draws every place of a ribbon; and the frame drawn so looks as the frame drawn through every place: a fraction of a
/// level of light on average, a pixel here and there on a bright ribbon's edge more.
/// </summary>
public sealed class OrbRibbonLodTests(ITestOutputHelper output)
{
    private const int Second = OrbOpening.FramesPerSecond;
    private const float Tolerance = 0.05f;
    private const int Size = 560;

    [Fact]
    public void AStraightRunIsDrawnThroughItsEndsAndACornerOrANewWidthKeepsAPlace()
    {
        int[] kept = new int[12];
        Vector3[] straight = [.. Enumerable.Range(0, 10).Select(at => new Vector3(at * 0.3f, at * 0.1f, 2))];
        float[] even = [.. Enumerable.Repeat(1f, 10)];
        Kept(straight, even, kept).Should().Equal([0, 9], "a straight run needs only its ends");

        Vector3[] corner = [.. Enumerable.Range(0, 10).Select(at => at <= 5 ? new Vector3(at, 0, 0) : new Vector3(5, at - 5, 0))];
        Kept(corner, even, kept).Should().Equal([0, 5, 9], "the corner is kept");

        float[] swell = [1, 1, 1, 1, 1.5f, 1.5f, 1.5f, 1.5f, 1.5f, 1.5f];
        Kept(straight, swell, kept).Should().Equal([0, 3, 4, 9], "a new width keeps the places on both sides of its step");

        Vector3[] back = [.. Enumerable.Range(0, 8).Select(at => new Vector3(at <= 4 ? at : 8 - at, 0, 0))];
        Kept(back, even[..8], kept).Should().Equal([0, 4, 7], "a path that turns back along itself keeps its turn");
    }

    [Fact]
    public void ARibbonRunsFromItsNewestPlaceToItsOldestWithinTheToleranceOfEveryPlaceItLeavesOut()
    {
        OrbFlow flow = OrbFlow.Create();
        OrbRibbonKeys keys = OrbRibbonKeys.Create(6);
        int[] kept = new int[OrbFlow.Trail];
        int checkedPlaces = 0;
        for (long tick = 0; tick <= 3 * Second; tick++)
        {
            flow.MoveToTick(tick, faster: true);
            keys.Update(flow, Tolerance);
            if (tick % 20 != 0)
            {
                continue;
            }

            for (int particle = 0; particle < OrbFlow.Count; particle += 7)
            {
                int count = Count(flow, particle);
                if (!flow.Alive(particle) || count < 2)
                {
                    continue;
                }

                int kepts = keys.Places(particle, tick, count, kept);
                kept[0].Should().Be(0, "a ribbon starts at the particle's newest place");
                kept[kepts - 1].Should().Be(count - 1, "and ends at its oldest");
                for (int at = 1; at < kepts; at++)
                {
                    (kept[at] - kept[at - 1]).Should().BeInRange(1, OrbRibbonKeys.Block, "no straight run is longer than a block");
                    for (int m = kept[at - 1] + 1; m < kept[at]; m++)
                    {
                        Off(Place(flow, particle, m), Place(flow, particle, kept[at - 1]), Place(flow, particle, kept[at]))
                            .Should().BeLessThanOrEqualTo(2 * Tolerance, "a left-out place lies on the drawn run");
                        checkedPlaces++;
                    }
                }
            }
        }

        checkedPlaces.Should().BeGreaterThan(10000, "most places are left out");
    }

    [Fact]
    public void ThePlacesChosenAtATickAreTheSameSteppedFrameByFrameOrChosenAtOnce()
    {
        OrbFlow stepped = OrbFlow.Create();
        OrbRibbonKeys steppedKeys = OrbRibbonKeys.Create(6);
        for (long tick = 0; tick <= 7 * Second; tick += tick % 3 == 0 ? 1 : 2)
        {
            stepped.MoveToTick(tick, faster: true);
            steppedKeys.Update(stepped, tick == Second ? Tolerance * 2 : Tolerance);
        }

        stepped.MoveToTick(7 * Second, faster: true);
        steppedKeys.Update(stepped, Tolerance);
        OrbFlow jumped = OrbFlow.Create();
        OrbRibbonKeys jumpedKeys = OrbRibbonKeys.Create(6);
        jumped.MoveToTick(20 * Second, faster: true);
        jumpedKeys.Update(jumped, Tolerance);
        jumped.MoveToTick(7 * Second, faster: true);
        jumpedKeys.Update(jumped, Tolerance);

        jumped.Places.ToArray().Should().Equal(stepped.Places.ToArray(), "the flow at a tick is the same however it got there");
        int[] a = new int[OrbFlow.Trail];
        int[] b = new int[OrbFlow.Trail];
        for (int particle = 0; particle < OrbFlow.Count; particle++)
        {
            int count = Count(stepped, particle);
            if (!stepped.Alive(particle) || count < 2)
            {
                continue;
            }

            int one = steppedKeys.Places(particle, stepped.Tick, count, a);
            int other = jumpedKeys.Places(particle, jumped.Tick, count, b);
            b[..other].Should().Equal(a[..one], "the places come from the flow's places at the tick and the tolerance alone");
        }
    }

    [Fact]
    public void AnIdleFrameHandsSkiaAThirdOfTheVerticesOrFewerAndADegradedJerkDrawsEveryPlace()
    {
        using TestLayer layer = TestLookup.Begin(Unfaked.Production);
        using OrbScene scene = Scene();
        var cost = new OrbFrameCost();
        scene.Cost = cost;
        using var nothing = new SKNoDrawCanvas(Size, Size);
        OrbPose idle = OrbPose.AtRest(OrbLook.Idle) with { Faster = true };
        scene.Draw(nothing, 6, SKRect.Create(Size, Size), idle);
        int shown = cost.Vertices;
        int shownPlaces = cost.Places;
        scene.EveryPlace = true;
        scene.Draw(nothing, 6, SKRect.Create(Size, Size), idle);
        int every = cost.Vertices;
        scene.EveryPlace = false;
        scene.Draw(nothing, 6, SKRect.Create(Size, Size), idle with { Degraded = new OrbDegradedLook(0, 7, 0.5) });
        int jerked = cost.Places;

        // Before, a frame handed every particle's whole trail: 4,000 ribbons of 36 places, 3 vertices each.
        const int before = OrbFlow.Count * OrbFlow.Trail * 3;
        output.WriteLine($"An idle frame hands Skia {shown:N0} vertices; through every place of its live ribbons, {every:N0}; before, {before:N0} and more.");
        shown.Should().BeLessThanOrEqualTo(before / 3, "a ribbon's straight runs, faint tails and unlit links are left out");
        shown.Should().BeLessThan(every / 2);
        jerked.Should().BeGreaterThan(2 * shownPlaces, "a jerk shoves the orb in slices, so every place of a ribbon is drawn");
    }

    [Fact]
    public void LeavingOutWhatDoesNotShowChangesTheFrameByAFractionOfALevelOfLight()
    {
        using OrbScene shown = Scene();
        using OrbScene every = Scene();
        every.EveryPlace = true;
        long changed = 0;
        long far = 0;
        long total = 0;
        double sum = 0;
        int most = 0;
        foreach (double seconds in new[] { 4.0, 9.5, 17.25 })
        {
            using SKBitmap a = Draw(shown, seconds);
            using SKBitmap b = Draw(every, seconds);
            ReadOnlySpan<byte> pa = a.GetPixelSpan();
            ReadOnlySpan<byte> pb = b.GetPixelSpan();
            for (int at = 0; at < pa.Length; at++)
            {
                int difference = Math.Abs(pa[at] - pb[at]);
                most = Math.Max(most, difference);
                sum += difference;
                changed += difference > 4 ? 1 : 0;
                far += difference > 32 ? 1 : 0;
                total++;
            }
        }

        output.WriteLine(
            $"Frame drawn through what shows vs every place: mean {sum / total:0.000} levels of 255, most {most}; "
            + $"{100.0 * changed / total:0.000}% of channels off by more than 4, {100.0 * far / total:0.000}% by more than 32.");
        (sum / total).Should().BeLessThan(0.3, "the frames look the same");
        (changed / (double)total).Should().BeLessThan(0.01, "a ribbon moves less than a third of a pixel where it is drawn straight");
        (far / (double)total).Should().BeLessThan(0.0005, "only a pixel here and there on a bright ribbon's edge changes much");
    }

    private static int[] Kept(Vector3[] places, float[] widths, int[] into) =>
        into[..OrbRibbonPlaces.Keep(places, widths, Tolerance, into)];

    // The particle's places since it left the core, up to its trail.
    private static int Count(OrbFlow flow, int particle) =>
        (int)Math.Min(OrbFlow.Trail, Math.Min(Math.Round(flow.Age(particle) / OrbFlow.TickSeconds), flow.Tick) + 1);

    private static Vector3 Place(OrbFlow flow, int particle, int back)
    {
        int at = ((particle * OrbFlow.Trail) + ((flow.Head - back + OrbFlow.Trail) % OrbFlow.Trail)) * 4;
        return new Vector3(flow.Places[at], flow.Places[at + 1], flow.Places[at + 2]);
    }

    private static float Off(Vector3 place, Vector3 from, Vector3 to)
    {
        Vector3 way = to - from;
        float length = way.LengthSquared();
        float along = length > 0 ? Math.Clamp(Vector3.Dot(place - from, way) / length, 0, 1) : 0;
        return Vector3.Distance(place, from + (way * along));
    }

    private static OrbScene Scene() =>
        OrbScene.Create((width, height) => SKSurface.Create(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul)));

    private static SKBitmap Draw(OrbScene scene, double seconds)
    {
        using SKSurface surface = SKSurface.Create(new SKImageInfo(Size, Size, SKColorType.Bgra8888, SKAlphaType.Premul));
        surface.Canvas.Clear(OrbScene.Ground);
        scene.Draw(surface.Canvas, seconds, SKRect.Create(Size, Size), OrbPose.AtRest(OrbLook.Idle) with { Faster = true });
        using SKImage image = surface.Snapshot();
        return SKBitmap.FromImage(image);
    }
}
