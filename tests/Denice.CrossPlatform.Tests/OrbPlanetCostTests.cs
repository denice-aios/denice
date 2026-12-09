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
/// work on a canvas that draws nothing (built); the same frame recorded into a picture, which copies every vertex, sprite
/// and shader handed to Skia as a GPU canvas's draw calls do (handed); and the same frame drawn on a CPU raster surface,
/// the most the drawing itself can cost. It also reports the parts' own costs, the vertices handed to Skia a frame, and
/// the stored motion's file, bake time and memory. It sets no limit: the runners measure with coverage on, which slows
/// the code many times over, so the numbers are read, not checked.
/// </summary>
public sealed class OrbPlanetCostTests(ITestOutputHelper output)
{
    private const int Frames = OrbOpening.FramesPerSecond * 2;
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
        scene.Draw(nothing, 10, slot, idle);

        Cost built = PerFrame(clock, 10, seconds => scene.Draw(nothing, seconds, slot, idle));
        Cost handed = PerFrame(clock, 20, seconds =>
        {
            using var recorder = new SKPictureRecorder();
            SKCanvas canvas = recorder.BeginRecording(slot);
            scene.Draw(canvas, seconds, slot, idle);
            using SKPicture picture = recorder.EndRecording();
        });
        Cost rastered = PerFrame(clock, 30, seconds =>
        {
            raster.Canvas.Clear(OrbScene.Ground);
            scene.Draw(raster.Canvas, seconds, slot, idle);
        });

        output.WriteLine($"Planet orb at {Size} points, {Frames} frames: built {built}; built and handed to Skia (recorded) {handed}; drawn on the CPU raster {rastered}.");
        output.WriteLine($"Vertices handed to Skia a frame: {OrbPlanetCost.Vertices(scene):N0}.");
        foreach (OrbPlanetCost.Part part in OrbPlanetCost.Parts(slot))
        {
            part.Work(40);
            output.WriteLine($"  {part.Name}: {PerFrame(clock, 40, part.Work)}.");
        }

        long start = clock.GetTimestamp();
        OrbMotion baked = OrbMotionBake.Bake();
        double bakeSeconds = clock.GetElapsedTime(start).TotalSeconds;
        byte[] file = baked.Write();
        long held = OrbPlanetCost.Held(OrbMotion.Read(file));
        output.WriteLine($"Stored motion: {file.Length / 1e6:0.00} MB file, baked in {bakeSeconds:0.0} s, {held / 1e6:0.00} MB held once read.");
        built.Median.Should().BePositive();
        rastered.Median.Should().BePositive();
    }

    // A frame's cost on the wall clock: the quickest frame (the work alone, on a machine busy with other work), the median
    // frame, and the mean.
    private static Cost PerFrame(TimeProvider clock, double from, Action<double> frame)
    {
        double[] each = new double[Frames];
        for (int at = 0; at < Frames; at++)
        {
            long start = clock.GetTimestamp();
            frame(from + ((at + 1.0) / OrbOpening.FramesPerSecond));
            each[at] = clock.GetElapsedTime(start).TotalMilliseconds;
        }

        return new Cost(each.Min(), each.Order().ElementAt(Frames / 2), each.Average());
    }

    private sealed record Cost(double Least, double Median, double Mean)
    {
        public override string ToString() => $"{Least:0.00} ms quickest, {Median:0.00} ms median ({Mean:0.00} mean) a frame";
    }
}
