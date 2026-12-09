// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.Desktop.Frames;
using Denice.TestHelpers;
using FluentAssertions;
using SkiaSharp;
using Xunit;
using Xunit.Abstractions;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// What the planet orb costs a frame, measured on the real clock (so it runs with the hardware fixtures): the frame's own
/// work, the flow moved on one tick and every crust dot, link and ribbon built and handed to Skia, on a canvas that draws
/// nothing; and the same frame drawn on a CPU raster surface, the most the drawing itself can cost. It reports the averages
/// over half a second of frames at the design's orb size, each stage's share of a frame, and the vertices a frame hands to
/// Skia. It sets no limit: the runners measure with coverage on, which slows the code many times over, so the numbers are
/// read, not checked.
/// </summary>
public sealed class OrbPlanetCostTests(ITestOutputHelper output)
{
    private const int Frames = OrbOpening.FramesPerSecond / 2;
    private const int Size = 560;

    [Fact]
    [Trait("Category", "GpuHardware")]
    public void APlanetFramesCostIsMeasured()
    {
        using TestLayer layer = TestLookup.Begin(Unfaked.Production);
        TimeProvider clock = ServiceLookup.Get<TimeProvider>();
        using OrbScene scene = OrbScene.Create((width, height) => SKSurface.Create(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul)));
        using var nothing = new SKNoDrawCanvas(Size, Size);
        using SKSurface raster = SKSurface.Create(new SKImageInfo(Size, Size, SKColorType.Bgra8888, SKAlphaType.Premul));
        var slot = SKRect.Create(Size, Size);
        OrbPose idle = OrbPose.AtRest(OrbLook.Idle) with { Faster = true };

        // A second of frames first, so the timed frames run the fully compiled code from where the flow stands.
        for (int frame = 0; frame <= OrbOpening.FramesPerSecond; frame++)
        {
            scene.Draw(nothing, 9 + ((double)frame / OrbOpening.FramesPerSecond), slot, idle);
        }

        long start = clock.GetTimestamp();
        for (int frame = 1; frame <= Frames; frame++)
        {
            scene.Draw(nothing, 10 + ((double)frame / OrbOpening.FramesPerSecond), slot, idle);
        }

        double built = clock.GetElapsedTime(start).TotalMilliseconds / Frames;
        scene.Draw(nothing, 30, slot, idle);
        var cost = new OrbFrameCost();
        scene.Cost = cost;
        for (int frame = 1; frame <= Frames; frame++)
        {
            scene.Draw(nothing, 30 + ((double)frame / OrbOpening.FramesPerSecond), slot, idle);
        }

        output.WriteLine(
            $"Stages a frame (ms): flow {cost.Milliseconds(OrbFrameStage.Flow):0.00}, crust glow {cost.Milliseconds(OrbFrameStage.Glow):0.00}, "
            + $"crust {cost.Milliseconds(OrbFrameStage.Crust):0.00}, ribbons built {cost.Milliseconds(OrbFrameStage.Ribbons):0.00}, "
            + $"handed to Skia {cost.Milliseconds(OrbFrameStage.HandOff):0.00}, core {cost.Milliseconds(OrbFrameStage.Core):0.00}; "
            + $"{cost.Vertices:N0} vertices and {cost.Sprites:N0} sprites handed to Skia in the last frame, "
            + $"its {cost.Strips:N0} links and ribbons drawn through {cost.Places:N0} places.");
        start = clock.GetTimestamp();
        for (int frame = 1; frame <= Frames; frame++)
        {
            raster.Canvas.Clear(OrbScene.Ground);
            scene.Draw(raster.Canvas, 20 + ((double)frame / OrbOpening.FramesPerSecond), slot, idle);
        }

        double rastered = clock.GetElapsedTime(start).TotalMilliseconds / Frames;
        output.WriteLine($"Planet orb at {Size} points: {built:0.00} ms a frame built (flow, crust, ribbons, Skia's vertices); {rastered:0.00} ms a frame drawn on the CPU raster.");
        built.Should().BePositive();
        cost.Vertices.Should().BePositive();
        rastered.Should().BePositive();
    }
}
