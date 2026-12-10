// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Desktop.Boot;
using Denice.Desktop.Frames;
using Denice.TestHelpers;
using FluentAssertions;
using SkiaSharp;
using Xunit;
using Xunit.Abstractions;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The one shared measure of what the orb costs, on the real clock (so it runs with the hardware fixtures): for each part of
/// the show (the logo stretch, the idle orb, and the idle orb while Degraded), in each Reduce Motion mode, the CPU
/// milliseconds a frame takes to build (everything worked out and handed to Skia, on a canvas that draws nothing) and to
/// draw on a CPU raster surface, and the vertices a frame hands to Skia; and the bytes the orb ships. It sets no limit: the
/// runners measure with coverage on, which slows the code many times over, so the numbers are read, not checked.
/// </summary>
[Trait("Category", "GpuHardware")]
public sealed class OrbCostTests(ITestOutputHelper output)
{
    private const int Size = 560;
    private const double Frame = 1.0 / OrbOpening.FramesPerSecond;

    // Each part: when it starts and ends (from the show's start, Ready at its start) and whether a part is Down.
    private static Part[] Parts =>
    [
        new("Logo stretch", 40, 140, false),
        new("Idle", 600, 900, false),
        new("Degraded", 960, 1260, true),
    ];

    [Fact]
    public void TheOrbsCostIsMeasuredPartByPart()
    {
        using TestLayer layer = TestLookup.Begin(Unfaked.Production);
        long shipped = new[] { BootAssets.OrbMotion, BootAssets.Coin, BootAssets.Mark }.Sum(name => (long)BootAssets.Read(name).Length);
        output.WriteLine($"The fog's work split across {Workers()} workers: half of this machine's logical processors.");
        output.WriteLine($"Bytes the orb ships (both Reduce Motion modes play the same files): {shipped:N0}, of which motion {BootAssets.Read(BootAssets.OrbMotion).Length:N0}, coin {BootAssets.Read(BootAssets.Coin).Length:N0}, mark {BootAssets.Read(BootAssets.Mark).Length:N0}.");
        foreach (bool reduced in new[] { true, false })
        {
            foreach (Part part in Parts)
            {
                Measured measured = Measure(part, reduced);
                output.WriteLine($"{part.Name}, Reduce Motion {(reduced ? "on" : "off")}: {measured.Built:0.00} ms a frame built, {measured.Rastered:0.00} ms drawn on the CPU raster; {measured.Vertices:N0} vertices a frame on average, {measured.MostVertices:N0} at most; stages (ms) {measured.Stages}.");
                measured.Built.Should().BePositive();
                measured.Vertices.Should().BePositive();
            }
        }

        shipped.Should().BePositive();
    }

    [Fact]
    public void ADegradedFrame_CostsLittleMoreThanAnIdleOne()
    {
        // Degraded must hold 60 frames a second: its frame is built in no more than a quarter more time than idle's, which a
        // Release build on the Mac takes well inside 16.7 ms (relative, as runners differ); enforced in the pass without coverage.
        using TestLayer layer = TestLookup.Begin(Unfaked.Production);
        Measured idle = Measure(Parts[1], reduced: false);
        Measured degraded = Measure(Parts[2], reduced: false);
        output.WriteLine($"Idle {idle.Built:0.00} ms a frame built; Degraded {degraded.Built:0.00} ms.");
        output.WriteLine($"Idle by stage: {idle.Stages}.");
        output.WriteLine($"Degraded by stage: {degraded.Stages}.");
        CoverageRun.RealTimeLimit(() => degraded.Built.Should().BeLessThan(idle.Built * 1.25, "cutting the lines at the slices costs little"), output.WriteLine, "Degraded's cost");
        degraded.Vertices.Should().BeLessThan(idle.Vertices * 6 / 5, "a jerk leaves out what does not show, as idle does");
    }

    private static Measured Measure(Part part, bool reduced)
    {
        TimeProvider clock = ServiceLookup.Get<TimeProvider>();
        using OrbScene scene = OrbScene.Create((width, height) => SKSurface.Create(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul)), Workers());
        using var nothing = new SKNoDrawCanvas(Size, Size);
        using SKSurface raster = SKSurface.Create(new SKImageInfo(Size, Size, SKColorType.Bgra8888, SKAlphaType.Premul));
        var slot = SKRect.Create(Size, Size);
        OrbPose[] poses = Poses(part, reduced);
        var cost = new OrbFrameCost();

        // Once untimed, so the timed frames run the fully compiled code.
        Play(scene, nothing, slot, poses, part);
        scene.Cost = cost;
        long most = 0;
        long vertices = 0;
        long start = clock.GetTimestamp();
        for (int frame = 0; frame < poses.Length; frame++)
        {
            scene.Draw(nothing, (part.From + frame) * Frame, slot, poses[frame]);
            vertices += cost.Vertices;
            most = Math.Max(most, cost.Vertices);
        }

        double built = clock.GetElapsedTime(start).TotalMilliseconds / poses.Length;
        string stages = string.Join(", ", Enum.GetValues<OrbFrameStage>().Select(stage => string.Create(CultureInfo.InvariantCulture, $"{stage} {cost.Milliseconds(stage):0.00}")));
        scene.Cost = null;
        start = clock.GetTimestamp();
        for (int frame = 0; frame < poses.Length; frame++)
        {
            raster.Canvas.Clear(OrbScene.Ground);
            scene.Draw(raster.Canvas, (part.From + frame) * Frame, slot, poses[frame]);
        }

        double rastered = clock.GetElapsedTime(start).TotalMilliseconds / poses.Length;
        return new Measured(built, rastered, vertices / poses.Length, most, stages);
    }

    // The fog's workers, as the app splits it on this machine: half its logical processors.
    private static int Workers() => OrbWorkers.CountFor(ServiceLookup.Get<IMachineFacts>().Processor.LogicalThreads);

    private static void Play(OrbScene scene, SKCanvas canvas, SKRect slot, OrbPose[] poses, Part part)
    {
        for (int frame = 0; frame < poses.Length; frame++)
        {
            scene.Draw(canvas, (part.From + frame) * Frame, slot, poses[frame]);
        }
    }

    // The show's poses over a part, played from its start with Denice ready at once.
    private static OrbPose[] Poses(Part part, bool reduced)
    {
        BootShow show = BootShow.Create();
        show.FollowMotion(reduced);
        show.Ready(0);
        var poses = new List<OrbPose>();
        for (int frame = 0; frame < part.To; frame++)
        {
            OrbPose pose = show.Advance(frame * Frame, anyDown: part.Down && frame >= part.From - 60);
            if (frame >= part.From)
            {
                poses.Add(pose);
            }
        }

        return [.. poses];
    }

    private sealed record Part(string Name, int From, int To, bool Down);

    private sealed record Measured(double Built, double Rastered, long Vertices, long MostVertices, string Stages);
}
