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
/// straight runs, never farther than the tolerance from a place it leaves out; an idle frame hands Skia a third of the vertices or fewer; a Degraded jerk still
/// draws every place of a ribbon; and the frame drawn so looks as the frame drawn through every place: a fraction of a
/// level of light on average, a pixel here and there on a bright ribbon's edge more.
/// </summary>
public sealed class OrbRibbonLodTests(ITestOutputHelper output)
{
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
    public void AnIdleFrameHandsSkiaAThirdOfTheVerticesOrFewer_AndADegradedJerkKeepsThatAndBreaksItsLinesAtTheSlices()
    {
        using TestLayer layer = TestLookup.Begin(Unfaked.Production);
        using OrbScene scene = Scene();
        var cost = new OrbFrameCost();
        scene.Cost = cost;
        using var nothing = new SKNoDrawCanvas(Size, Size);
        OrbPose idle = OrbPose.AtRest(OrbLook.Idle) with { Faster = true };
        scene.Draw(nothing, 6, SKRect.Create(Size, Size), idle);
        int shown = cost.Vertices;
        int shownStrips = cost.Strips;
        scene.EveryPlace = true;
        scene.Draw(nothing, 6, SKRect.Create(Size, Size), idle);
        int every = cost.Vertices;
        scene.EveryPlace = false;
        scene.Draw(nothing, 6, SKRect.Create(Size, Size), idle with { Degraded = new OrbDegradedLook(0, 7, 0.5) });
        int jerked = cost.Vertices;
        int jerkedStrips = cost.Strips;

        // Before, a frame handed every particle's whole trail: 4,000 ribbons of 36 places, 3 vertices each.
        const int before = OrbFlow.Count * OrbFlow.Trail * 3;
        output.WriteLine($"An idle frame hands Skia {shown:N0} vertices; through every place of its live ribbons, {every:N0}; before, {before:N0} and more.");
        shown.Should().BeLessThanOrEqualTo(before / 3, "a ribbon's straight runs, faint tails and unlit links are left out");
        shown.Should().BeLessThan(every, "the stored fog's ribbons are already a few places each, so leaving out straight runs and faint tails trims what is left");
        jerkedStrips.Should().BeGreaterThan(shownStrips, "a jerk breaks the lines and ribbons where they cross its slices");
        jerked.Should().BeLessThan(every, "and still leaves out what does not show");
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

    private static OrbScene Scene() =>
        OrbScene.Create((width, height) => SKSurface.Create(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul)));

    private static SKBitmap Draw(OrbScene scene, double seconds)
    {
        using SKSurface surface = SKSurface.Create(new SKImageInfo(Size, Size, SKColorType.Bgra8888, SKAlphaType.Premul));
        surface.Canvas.Clear(SceneDrawing.Ground);
        scene.Draw(surface.Canvas, seconds, SKRect.Create(Size, Size), OrbPose.AtRest(OrbLook.Idle) with { Faster = true });
        using SKImage image = surface.Snapshot();
        return SKBitmap.FromImage(image);
    }
}
