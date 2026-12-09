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
/// What the planet orb costs, measured on the real clock (so it runs with the hardware fixtures): a frame's own work on
/// the boot show's idle walk, every crust dot, link and ribbon built and handed to Skia on a canvas that draws nothing;
/// its parts (the fog's flow moved on one frame, the crust's glow from the landings, and Skia's copy of the ribbons'
/// vertices); the same frame drawn on a CPU raster surface; the vertices handed to Skia a frame; and the stored motion's
/// bake: its file's size, its time, and the memory the motion and the orb hold. It reports, at the design's orb size, the
/// best of three runs of two seconds of frames. It sets no limit: the runners measure with coverage on, which slows the
/// code many times over, so the numbers are read, not checked.
/// </summary>
public sealed class OrbPlanetCostTests(ITestOutputHelper output)
{
    private const int Frames = OrbOpening.FramesPerSecond * 2;
    private const int Runs = 3;
    private const int Size = 560;
    private const double From = 10;

    [Fact]
    [Trait("Category", "GpuHardware")]
    public void APlanetFramesCostIsMeasured()
    {
        using TestLayer layer = TestLookup.Begin(Unfaked.Production);
        TimeProvider clock = ServiceLookup.Get<TimeProvider>();
        OrbMotion.Stored.Graph.KeyCount.Should().BePositive();
        long allocated = GC.GetAllocatedBytesForCurrentThread();
        using OrbScene scene = Scene();
        long sceneAllocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
        using var nothing = new SKNoDrawCanvas(Size, Size);
        using SKSurface raster = SKSurface.Create(new SKImageInfo(Size, Size, SKColorType.Bgra8888, SKAlphaType.Premul));
        var slot = SKRect.Create(Size, Size);
        OrbPose[] walk = Walk();

        double built = Best(clock, frame => scene.Draw(nothing, Seconds(frame), slot, walk[frame]));
        double rastered = Best(clock, frame =>
        {
            raster.Canvas.Clear(OrbScene.Ground);
            scene.Draw(raster.Canvas, Seconds(frame), slot, walk[frame]);
        });

        output.WriteLine($"Planet orb at {Size} points, best of {Runs} runs of {Frames} frames on the boot show's idle walk:");
        output.WriteLine($"  built a frame (everything but drawing): {built:0.00} ms; drawn on the CPU raster: {rastered:0.00} ms");
        output.WriteLine($"  vertices handed to Skia a frame: {Vertices(scene):N0}; the orb's own memory (allocated making it, the stored motion already read): {sceneAllocated / 1e6:0.0} MB");
        built.Should().BePositive();
        rastered.Should().BePositive();
    }

    [Fact]
    [Trait("Category", "GpuHardware")]
    public void TheFogsPartsCostIsMeasured()
    {
        using TestLayer layer = TestLookup.Begin(Unfaked.Production);
        TimeProvider clock = ServiceLookup.Get<TimeProvider>();
        OrbFlow flow = OrbFlow.Create();
        flow.MoveTo(Seconds(0), faster: true);
        double flowed = Best(clock, frame => flow.MoveTo(Seconds(frame), faster: true));
        OrbCrust crust = OrbCrust.Create(OrbParticles.Create());
        double glowed = Best(clock, _ => crust.Feed(flow, (2 * Math.PI / OrbScene.FogTurnSeconds) - (2 * Math.PI / OrbScene.CrustTurnSeconds)));
        OrbLines ribbons = OrbLines.Create(OrbFlow.Count, OrbFlow.Trail);
        double handed = Best(clock, _ => Strips(ribbons, OrbFlow.Count, OrbFlow.Trail));

        output.WriteLine($"Fog's parts a frame: the flow moved on {flowed:0.00} ms; the crust's glow {glowed:0.00} ms; {OrbFlow.Count:N0} ribbons of {OrbFlow.Trail} places made strips and handed to Skia {handed:0.00} ms");
        flowed.Should().BePositive();
    }

    [Fact]
    [Trait("Category", "GpuHardware")]
    public void TheStoredMotionsBakeIsMeasured()
    {
        using TestLayer layer = TestLookup.Begin(Unfaked.Production);
        TimeProvider clock = ServiceLookup.Get<TimeProvider>();
        long start = clock.GetTimestamp();
        OrbMotion baked = OrbMotionBake.Bake();
        double bakeSeconds = clock.GetElapsedTime(start).TotalSeconds;
        byte[] bytes = baked.Write();
        long allocated = GC.GetAllocatedBytesForCurrentThread();
        OrbMotion read = OrbMotion.Read(bytes);
        long readAllocated = GC.GetAllocatedBytesForCurrentThread() - allocated;

        output.WriteLine($"Stored motion: {bytes.Length / 1e6:0.00} MB, baked in {bakeSeconds:0.0} s; reading it allocates {readAllocated / 1e6:0.0} MB (its file's bytes and the motion held)");
        read.Graph.KeyCount.Should().Be(baked.Graph.KeyCount);
    }

    private static OrbScene Scene() =>
        OrbScene.Create((width, height) => SKSurface.Create(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul)));

    /// <summary>The vertices a frame hands to Skia: every batch of the crust's links and of the fog's ribbons, whole.</summary>
    private static int Vertices(OrbScene scene)
    {
        OrbLines ribbons = OrbLines.Create(OrbFlow.Count, OrbFlow.Trail);
        int ribbonBatches = (OrbFlow.Count + ribbons.PerBatch - 1) / ribbons.PerBatch;
        int linkBatches = ((scene.CrustLinks.Length / 2) + OrbLines.BatchLines - 1) / OrbLines.BatchLines;
        return (ribbonBatches * ribbons.PerBatch * OrbFlow.Trail * 3) + (linkBatches * OrbLines.BatchLines * 2 * 3);
    }

    /// <summary>Strips of a number of places, made and handed to Skia on a canvas that draws nothing.</summary>
    private static void Strips(OrbLines ribbons, int count, int places)
    {
        SKPoint[] at = [.. Enumerable.Range(0, places).Select(place => new SKPoint(place, place))];
        float[] widths = [.. Enumerable.Repeat(1f, places)];
        SKColor[] colors = [.. Enumerable.Repeat(SKColors.White, places)];
        using var nothing = new SKNoDrawCanvas(Size, Size);
        using var paint = new SKPaint { BlendMode = SKBlendMode.Plus };
        for (int strip = 0; strip < count; strip++)
        {
            ribbons.Add(at, widths, colors);
        }

        ribbons.Draw(nothing, paint);
    }

    private static double Seconds(int frame) => From + ((double)frame / OrbOpening.FramesPerSecond);

    /// <summary>The boot show's poses, frame by frame, from its start through the measured frames, ready at once.</summary>
    private static OrbPose[] Walk()
    {
        BootShow show = BootShow.Create();
        show.FollowMotion(reduced: false);
        show.Ready(0);
        OrbPose[] poses = new OrbPose[Frames * Runs];
        for (int frame = 0; frame < From * OrbOpening.FramesPerSecond; frame++)
        {
            show.Advance((double)frame / OrbOpening.FramesPerSecond);
        }

        for (int frame = 0; frame < poses.Length; frame++)
        {
            poses[frame] = show.Advance(Seconds(frame));
        }

        return poses;
    }

    /// <summary>The best of the runs' average time a frame, in milliseconds; each run its own frames.</summary>
    private static double Best(TimeProvider clock, Action<int> frame)
    {
        double best = double.MaxValue;
        for (int run = 0; run < Runs; run++)
        {
            long start = clock.GetTimestamp();
            for (int at = run * Frames; at < (run + 1) * Frames; at++)
            {
                frame(at);
            }

            best = Math.Min(best, clock.GetElapsedTime(start).TotalMilliseconds / Frames);
        }

        return best;
    }
}
