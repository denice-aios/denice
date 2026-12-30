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
/// draw on a CPU raster surface, and the vertices a frame hands to Skia; and the bytes the orb ships. The numbers are read,
/// not checked; the one limit, Degraded's cost against idle's, is relative and enforced only without coverage, which slows
/// the code many times over.
/// </summary>
[Trait("Category", "GpuHardware")]
public sealed class OrbCostTests(ITestOutputHelper output)
{
    private const int Size = 560;
    private const double Frame = 1.0 / OrbOpening.FramesPerSecond;

    // The most a Degraded frame may cost against an idle one (89b84d25).
    private const double DegradedLimit = 1.25;

    // The Degraded check's pairs: idle's frames then Degraded's, timed back to back, so a slow spell on the runner lands on
    // both halves of a pair alike; the median of the pairs' Degraded/idle ratios is the check's ratio, which a few spoilt
    // pairs cannot move. Odd, so the median is one pair's. The coverage pass, which does not enforce the ratio and runs the
    // code many times slower, times one pair: it runs every line the fifteen do.
    private static readonly int Pairs = CoverageRun.Instrumented ? 1 : 15;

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
        // Idle and Degraded are timed back to back in each of Pairs pairs, and the median pair's Degraded/idle ratio is
        // compared: a slow spell on the runner slows both halves of a pair alike, and a pair it splits sits in a tail the
        // median does not reach.
        using TestLayer layer = TestLookup.Begin(Unfaked.Production);
        using var idleScene = new Played(Parts[1], reduced: false);
        using var degradedScene = new Played(Parts[2], reduced: false);
        var pairs = new List<Pair>(Pairs);
        for (int pair = 0; pair < Pairs; pair++)
        {
            var timed = new Pair(idleScene.Build(), degradedScene.Build());
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Pair {pair + 1}: idle {timed.Idle.Milliseconds:0.00} ms a frame built, Degraded {timed.Degraded.Milliseconds:0.00} ms; ratio {timed.Ratio:0.000}."));
            pairs.Add(timed);
        }

        Pair median = pairs.OrderBy(timed => timed.Ratio).ElementAt(Pairs / 2);
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Ratios: median {median.Ratio:0.000}, lowest {pairs.Min(timed => timed.Ratio):0.000}, highest {pairs.Max(timed => timed.Ratio):0.000}; limit {DegradedLimit:0.000}."));
        output.WriteLine($"Median pair, idle by stage: {median.Idle.Stages}.");
        output.WriteLine($"Median pair, Degraded by stage: {median.Degraded.Stages}.");
        CoverageRun.RealTimeLimit(() => median.Ratio.Should().BeLessThan(DegradedLimit, "cutting the lines at the slices costs little"), output.WriteLine, "Degraded's cost");
        median.Degraded.Vertices.Should().BeLessThan(median.Idle.Vertices * 6 / 5, "a jerk leaves out what does not show, as idle does");
    }

    private static Measured Measure(Part part, bool reduced)
    {
        using var played = new Played(part, reduced);
        Built built = played.Build();
        return new Measured(built.Milliseconds, played.Raster(), built.Vertices, built.MostVertices, built.Stages);
    }

    // The fog's workers, as the app splits it on this machine: half its logical processors.
    private static int Workers() => OrbWorkers.CountFor(ServiceLookup.Get<IMachineFacts>().Processor.LogicalThreads);

    private sealed record Part(string Name, int From, int To, bool Down);

    // One timed pass of a part's frames built: the milliseconds a frame, the vertices a frame on average and at most, and the
    // milliseconds by stage.
    private sealed record Built(double Milliseconds, long Vertices, long MostVertices, string Stages);

    // One pair of the Degraded check: idle's frames built, then Degraded's, back to back.
    private sealed record Pair(Built Idle, Built Degraded)
    {
        internal double Ratio => Degraded.Milliseconds / Idle.Milliseconds;
    }

    // A part's frames played in a scene of their own, once untimed when made (so the timed frames run the fully compiled
    // code), then timed as often as asked.
    private sealed class Played : IDisposable
    {
        private readonly TimeProvider _clock = ServiceLookup.Get<TimeProvider>();
        private readonly OrbScene _scene = OrbScene.Create((width, height) => SKSurface.Create(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul)), Workers());
        private readonly SKNoDrawCanvas _nothing = new(Size, Size);
        private readonly SKRect _slot = SKRect.Create(Size, Size);
        private readonly Part _part;
        private readonly OrbPose[] _poses;

        internal Played(Part part, bool reduced)
        {
            _part = part;
            _poses = Poses(part, reduced);
            Play(_nothing);
        }

        public void Dispose()
        {
            _nothing.Dispose();
            _scene.Dispose();
        }

        // Every frame built on a canvas that draws nothing, timed.
        internal Built Build()
        {
            var cost = new OrbFrameCost();
            _scene.Cost = cost;
            long most = 0;
            long vertices = 0;
            long start = _clock.GetTimestamp();
            for (int frame = 0; frame < _poses.Length; frame++)
            {
                _scene.Draw(_nothing, Seconds(frame), _slot, _poses[frame]);
                vertices += cost.Vertices;
                most = Math.Max(most, cost.Vertices);
            }

            double built = _clock.GetElapsedTime(start).TotalMilliseconds / _poses.Length;
            _scene.Cost = null;
            string stages = string.Join(", ", Enum.GetValues<OrbFrameStage>().Select(stage => string.Create(CultureInfo.InvariantCulture, $"{stage} {cost.Milliseconds(stage):0.00}")));
            return new Built(built, vertices / _poses.Length, most, stages);
        }

        // Every frame drawn on a CPU raster surface: the milliseconds a frame.
        internal double Raster()
        {
            using SKSurface raster = SKSurface.Create(new SKImageInfo(Size, Size, SKColorType.Bgra8888, SKAlphaType.Premul));
            long start = _clock.GetTimestamp();
            for (int frame = 0; frame < _poses.Length; frame++)
            {
                raster.Canvas.Clear(SceneDrawing.Ground);
                _scene.Draw(raster.Canvas, Seconds(frame), _slot, _poses[frame]);
            }

            return _clock.GetElapsedTime(start).TotalMilliseconds / _poses.Length;
        }

        // The show's poses over a part, played from its start with Denice ready at once.
        private static OrbPose[] Poses(Part part, bool reduced)
        {
            BootShow show = BootShow.Create();
            show.FollowMotion(reduced);
            show.Ready(0, static () => true);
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

        private void Play(SKCanvas canvas)
        {
            for (int frame = 0; frame < _poses.Length; frame++)
            {
                _scene.Draw(canvas, Seconds(frame), _slot, _poses[frame]);
            }
        }

        private double Seconds(int frame) => (_part.From + frame) * Frame;
    }

    private sealed record Measured(double Built, double Rastered, long Vertices, long MostVertices, string Stages);
}
