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
/// What the planet orb costs, measured on the real clock (so it runs with the hardware fixtures): a frame's own work, the
/// fog moved on one frame of its stored lanes, the crust fed by its landings, and every crust dot, link and ribbon built
/// and handed to Skia, on a canvas that draws nothing; the same frame drawn on a CPU raster surface, the most the drawing
/// itself can cost; the vertices a frame hands to Skia; and the stored motion's file, its bake and the memory it holds.
/// It reports averages over a second of frames at the design's orb size. It sets no limit: the runners measure with
/// coverage on, which slows the code many times over, so the numbers are read, not checked.
/// </summary>
public sealed class OrbPlanetCostTests(ITestOutputHelper output)
{
    private const int Frames = OrbOpening.FramesPerSecond;
    private const int Size = 560;
    private const int Across = 3;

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

        OrbFogPlay fog = OrbFogPlay.Create(OrbMotion.Stored.Fog);
        OrbCrust crust = OrbCrust.Create(OrbParticles.Create());
        fog.MoveToTick(600, faster: true);
        double moved = Average(clock, frame => fog.MoveToTick(600 + frame, faster: true));
        double fed = Average(clock, frame => crust.Feed(fog, (2 * Math.PI / OrbScene.FogTurnSeconds) - (2 * Math.PI / OrbScene.CrustTurnSeconds)));
        int alive = Enumerable.Range(0, fog.Count).Count(fog.Alive);

        double built = Average(clock, frame => scene.Draw(nothing, 10 + ((double)frame / OrbOpening.FramesPerSecond), slot, idle));
        double rastered = Average(clock, frame =>
        {
            raster.Canvas.Clear(OrbScene.Ground);
            scene.Draw(raster.Canvas, 20 + ((double)frame / OrbOpening.FramesPerSecond), slot, idle);
        });
        int perBatch = OrbLines.Create(fog.Count, OrbFogPlay.Trail).PerBatch;
        int handed = ((alive + perBatch - 1) / perBatch * perBatch * OrbFogPlay.Trail * Across) + (scene.CrustLinks.Length / 2 * 2 * Across);

        byte[] file = BootAssets.Read(BootAssets.OrbMotion);
        long memory = Held(OrbMotion.Read(file));
        long before = GC.GetAllocatedBytesForCurrentThread();
        GC.KeepAlive(OrbFogPlay.Create(OrbMotion.Stored.Fog));
        long playing = GC.GetAllocatedBytesForCurrentThread() - before;
        long start = clock.GetTimestamp();
        OrbMotionBake.Bake();
        double baked = clock.GetElapsedTime(start).TotalMilliseconds;

        output.WriteLine($"Planet orb at {Size} points, a frame: fog moved {moved:0.000} ms; crust fed {fed:0.000} ms; built {built:0.00} ms (fog, crust, ribbons, Skia's vertices); drawn on the CPU raster {rastered:0.00} ms.");
        output.WriteLine($"Ribbons alive {alive}; vertices handed to Skia {handed:N0}.");
        output.WriteLine($"Stored motion: file {file.Length:N0} bytes; held {memory:N0} bytes, the fog's play {playing:N0} bytes more; baked in {baked:0} ms.");
        built.Should().BePositive();
        rastered.Should().BePositive();
    }

    [Fact]
    [Trait("Category", "GpuHardware")]
    public void TheFogsSharedMotionsAreMeasured()
    {
        OrbFogBake.Recorded lanes = OrbFogBake.Record(faster: false);
        OrbFogBake.Recorded faster = OrbFogBake.Record(faster: true);
        double points = Size / 2 / Math.Tan(Math.PI / 8) / OrbScene.CameraZ;
        long full = (lanes.Trips.Sum(trip => (long)trip.Frames) + faster.Trips.Sum(trip => (long)trip.Frames)) * OrbFogLanes.Channels * sizeof(float);
        output.WriteLine($"The fog baked frame by frame: {full:N0} bytes, {lanes.Trips.Length} lanes a mode.");
        foreach (int motions in new[] { 1, 2, 3, 4, 6 })
        {
            OrbFog fog = OrbFogBake.Bake(lanes, faster, motions);
            Distance off = Off(lanes, fog.Lanes);
            long bytes = (fog.Lanes.Keys.Length + fog.Lanes.Weights.Length + fog.FasterLanes.Keys.Length + fog.FasterLanes.Weights.Length) * sizeof(float);
            output.WriteLine($"{motions} shared motions: {bytes:N0} bytes; off the flow {Math.Sqrt(off.Squares / off.Places) * points:0.000} points on average, {off.Farthest * points:0.00} at most (orb {Size} points wide).");
            off.Places.Should().BePositive();
        }
    }

    /// <summary>How far stored lanes' places are from the recorded flow's: the squares' sum, the farthest, and the places.</summary>
    private static Distance Off(OrbFogBake.Recorded recorded, OrbFogLanes lanes)
    {
        double squares = 0;
        double farthest = 0;
        long places = 0;
        for (int lane = 0; lane < lanes.Count; lane++)
        {
            float[] flow = recorded.Trips[lane].Places;
            for (int frame = 0; frame < lanes.Trip[lane]; frame++)
            {
                System.Numerics.Vector4 place = lanes.Place(lane, frame);
                double dx = place.X - flow[frame * OrbFogLanes.Channels];
                double dy = place.Y - flow[(frame * OrbFogLanes.Channels) + 1];
                double dz = place.Z - flow[(frame * OrbFogLanes.Channels) + 2];
                double off = (dx * dx) + (dy * dy) + (dz * dz);
                squares += off;
                farthest = Math.Max(farthest, Math.Sqrt(off));
                places++;
            }
        }

        return new Distance(squares, farthest, places);
    }

    /// <summary>The milliseconds a frame's work takes, on average over <see cref="Frames"/> frames.</summary>
    private static double Average(TimeProvider clock, Action<int> work)
    {
        long start = clock.GetTimestamp();
        for (int frame = 1; frame <= Frames; frame++)
        {
            work(frame);
        }

        return clock.GetElapsedTime(start).TotalMilliseconds / Frames;
    }

    /// <summary>The bytes the stored motion's own arrays hold.</summary>
    private static long Held(OrbMotion motion)
    {
        long floats = 0;
        foreach (OrbRig rig in new[] { motion.Core, motion.Shell })
        {
            floats += rig.PrimaryRest.Length + rig.KeyPoses.Length + rig.KeyTangents.Length + rig.Basis.Curves.Length + rig.RouteWeights.Length;
        }

        foreach (OrbFogLanes lanes in new[] { motion.Fog.Lanes, motion.Fog.FasterLanes })
        {
            floats += lanes.Keys.Length + lanes.Weights.Length + (lanes.Count * 3L) + (lanes.Count * 3L);
        }

        floats += motion.Fog.Basis.Curves.Length + motion.Fog.Drive.Length;
        floats += motion.Opening.Looks.Sum(track => (long)track.Length) + motion.Opening.Jitter.Sum(track => (long)track.Length) + motion.Opening.Spin.Sum(track => (long)track.Length) + motion.Opening.Shakes.Length;
        return floats * sizeof(float);
    }

    /// <summary>How far stored places are from the flow's.</summary>
    /// <param name="Squares">The squared distances' sum.</param>
    /// <param name="Farthest">The farthest.</param>
    /// <param name="Places">The places compared.</param>
    private sealed record Distance(double Squares, double Farthest, long Places);
}
