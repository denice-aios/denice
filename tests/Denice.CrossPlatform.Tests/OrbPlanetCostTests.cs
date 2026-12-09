// Copyright (c) Denice.ai. All rights reserved.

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
/// What the planet orb costs a frame, measured on the real clock (so it runs with the hardware fixtures): the frame's own
/// work, the flow moved on one tick and every crust dot, link and ribbon built and handed to Skia, on a canvas that draws
/// nothing; and the same frame drawn on a CPU raster surface, the most the drawing itself can cost. It reports the averages
/// over half a second of frames at the design's orb size. It sets no limit: the runners measure with coverage on, which
/// slows the code many times over, so the numbers are read, not checked.
/// </summary>
public sealed class OrbPlanetCostTests(ITestOutputHelper output)
{
    private const int Frames = OrbOpening.FramesPerSecond / 2;
    private const int Size = 560;
    private const int Rounds = 7;
    private const int RoundFrames = OrbOpening.FramesPerSecond;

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

        long start = clock.GetTimestamp();
        for (int frame = 1; frame <= Frames; frame++)
        {
            scene.Draw(nothing, 10 + ((double)frame / OrbOpening.FramesPerSecond), slot, idle);
        }

        double built = clock.GetElapsedTime(start).TotalMilliseconds / Frames;
        start = clock.GetTimestamp();
        for (int frame = 1; frame <= Frames; frame++)
        {
            raster.Canvas.Clear(OrbScene.Ground);
            scene.Draw(raster.Canvas, 20 + ((double)frame / OrbOpening.FramesPerSecond), slot, idle);
        }

        double rastered = clock.GetElapsedTime(start).TotalMilliseconds / Frames;
        output.WriteLine($"Planet orb at {Size} points: {built:0.00} ms a frame built (flow, crust, ribbons, Skia's vertices); {rastered:0.00} ms a frame drawn on the CPU raster.");
        built.Should().BePositive();
        rastered.Should().BePositive();
    }

    [Fact]
    [Trait("Category", "GpuHardware")]
    public void APlanetFramesCostIsMeasuredPartByPart()
    {
        using TestLayer layer = TestLookup.Begin(Unfaked.Production);
        TimeProvider clock = ServiceLookup.Get<TimeProvider>();
        byte[] file = BootAssets.Read(BootAssets.OrbMotion);
        long start = clock.GetTimestamp();
        OrbMotionBake.Bake();
        double bakeMs = clock.GetElapsedTime(start).TotalMilliseconds;
        long before = GC.GetAllocatedBytesForCurrentThread();
        OrbMotion motion = OrbMotion.Read(file);
        long motionBytes = GC.GetAllocatedBytesForCurrentThread() - before;
        before = GC.GetAllocatedBytesForCurrentThread();
        using OrbScene scene = OrbScene.Create((width, height) => SKSurface.Create(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul)));
        long sceneBytes = GC.GetAllocatedBytesForCurrentThread() - before;
        GC.KeepAlive(motion);

        Parts parts = MeasureParts(clock, scene);
        output.WriteLine($"Orb motion file: {file.Length:N0} bytes; bake {bakeMs:0} ms; {motionBytes:N0} bytes allocated reading it; {sceneBytes:N0} bytes allocated making the scene.");
        output.WriteLine($"A frame built at {Size} points, median of {Rounds} rounds of {RoundFrames}: {parts.Frame:0.00} ms; fog motion {parts.Motion:0.00} ms; crust feeding {parts.Feed:0.00} ms; ribbons handed to Skia {parts.Handed:0.00} ms ({parts.Vertices:N0} vertices); crust dots, links and ribbons built {parts.Frame - parts.Motion - parts.Feed - parts.Handed:0.00} ms; {parts.Allocated:N0} bytes allocated a frame.");
        parts.Frame.Should().BePositive();
    }

    private static Parts MeasureParts(TimeProvider clock, OrbScene scene)
    {
        using var nothing = new SKNoDrawCanvas(Size, Size);
        var slot = SKRect.Create(Size, Size);
        OrbPose idle = OrbPose.AtRest(OrbLook.Idle) with { Faster = true };
        OrbFog fog = OrbFog.Create(OrbMotion.Stored);
        OrbCrust crust = OrbCrust.Create(OrbParticles.Create());
        OrbLines ribbons = OrbLines.Create(fog.MostAlive, OrbFog.Places);
        float[][] trail = [.. Enumerable.Range(0, OrbFogLanes.Channels).Select(_ => new float[OrbFog.Places])];
        using var paint = new SKPaint { BlendMode = SKBlendMode.Plus };
        double turnBetween = (2 * Math.PI / OrbScene.FogTurnSeconds) - (2 * Math.PI / OrbScene.CrustTurnSeconds);
        double[][] rounds = [.. Enumerable.Range(0, 5).Select(_ => new double[Rounds])];
        long tick = 10 * OrbOpening.FramesPerSecond;
        scene.Draw(nothing, (double)tick / OrbOpening.FramesPerSecond, slot, idle);
        fog.MoveToTick(tick, idle.Faster);
        long allocated = 0;
        int strips = 0;
        for (int round = 0; round < Rounds; round++)
        {
            long first = tick;
            long allocatedFrom = GC.GetAllocatedBytesForCurrentThread();
            rounds[0][round] = Time(clock, frame => scene.Draw(nothing, (double)(first + frame) / OrbOpening.FramesPerSecond, slot, idle));
            allocated = (GC.GetAllocatedBytesForCurrentThread() - allocatedFrom) / RoundFrames;
            rounds[1][round] = Time(clock, frame =>
            {
                fog.MoveToTick(first + frame, idle.Faster);
                for (int particle = 0; particle < fog.Count; particle++)
                {
                    fog.Trail(particle, trail[0], trail[1], trail[2], trail[3]);
                }
            });
            rounds[2][round] = Time(clock, _ => crust.Feed(fog, turnBetween));
            strips = Strips(fog, ribbons, trail);
            rounds[3][round] = Time(clock, _ =>
            {
                ribbons.Draw(nothing, paint);
                Strips(fog, ribbons, trail);
            });
            rounds[4][round] = Time(clock, _ => Strips(fog, ribbons, trail));
            ribbons.Draw(nothing, paint);
            tick = first + RoundFrames;
        }

        return new Parts(Median(rounds[0]), Median(rounds[1]), Median(rounds[2]), Math.Max(0, Median(rounds[3]) - Median(rounds[4])), (long)strips * OrbFog.Places * 3, allocated);
    }

    // The average milliseconds of one round's frames.
    private static double Time(TimeProvider clock, Action<int> frame)
    {
        long start = clock.GetTimestamp();
        for (int at = 1; at <= RoundFrames; at++)
        {
            frame(at);
        }

        return clock.GetElapsedTime(start).TotalMilliseconds / RoundFrames;
    }

    private static double Median(double[] values)
    {
        double[] sorted = [.. values.Order()];
        return sorted[sorted.Length / 2];
    }

    // The fog's particles' ribbons as strips, straight from their places: the count and shape of the ribbons Skia takes.
    private static int Strips(OrbFog fog, OrbLines ribbons, float[][] trail)
    {
        Span<SKPoint> places = stackalloc SKPoint[OrbFog.Places];
        Span<float> widths = stackalloc float[OrbFog.Places];
        Span<SKColor> colors = stackalloc SKColor[OrbFog.Places];
        colors.Fill(SKColors.White);
        for (int particle = 0; particle < fog.Count; particle++)
        {
            fog.Trail(particle, trail[0], trail[1], trail[2], trail[3]);
            for (int m = 0; m < OrbFog.Places; m++)
            {
                places[m] = new SKPoint((Size / 2f) + (trail[0][m] * 9), (Size / 2f) - (trail[1][m] * 9));
                widths[m] = trail[3][m];
            }

            ribbons.Add(places, widths, colors);
        }

        return fog.Count;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    private readonly record struct Parts(double Frame, double Motion, double Feed, double Handed, long Vertices, long Allocated);
}
