// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Desktop.Boot;
using Denice.Desktop.Frames;
using FluentAssertions;
using SkiaSharp;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The fog's per-strand work split across workers (on every OS): half the machine's logical processors, decided in one
/// place; each part run once, at once, on its own thread; and the frames the split fog draws the same as one thread's.
/// </summary>
public sealed class OrbWorkersTests
{
    private const double Frame = 1.0 / OrbOpening.FramesPerSecond;
    private const int Size = 300;
    private const string Why = "the test's reason";

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 1)]
    [InlineData(3, 1)]
    [InlineData(4, 2)]
    [InlineData(10, 5)]
    [InlineData(16, 8)]
    [InlineData(64, 32)]
    public void TheWorkersAreHalfTheLogicalProcessors_AtLeastOne(int logicalThreads, int workers)
    {
        // Tim: "I'm good with CPU wokers but only for 1/2 the number of available threads on the system."
        OrbWorkers.CountFor(new MachineFact<int>(logicalThreads)).Should().Be(workers);
    }

    [Fact]
    public void WithNoKnownProcessorCount_TheFogIsDrawnOnOneThread()
    {
        OrbWorkers.CountFor(new MachineFact<int>(MachineFactState.Unknown, Why)).Should().Be(1, "the work is never spread on a guess");
        OrbWorkers.CountFor(new MachineFact<int>(MachineFactState.NotApplicable, null)).Should().Be(1);
    }

    [Fact]
    public void EachPartRunsOnceAtOnce_PartZeroOnTheCallingThread()
    {
        using OrbWorkers workers = OrbWorkers.Create(4);
        workers.Count.Should().Be(4);
        var threads = new Thread[4];
        int[] runs = new int[4];
        using var together = new Barrier(4);
        Action<int> work = part =>
        {
            threads[part] = Thread.CurrentThread;
            runs[part]++;
            together.SignalAndWait();
        };

        for (int time = 0; time < 50; time++)
        {
            workers.Run(work);
        }

        runs.Should().OnlyContain(count => count == 50, "every part runs once each time");
        threads[0].Should().BeSameAs(Thread.CurrentThread);
        threads.Distinct().Should().HaveCount(4, "the parts run on their own threads, all at once (they meet at a barrier)");
    }

    [Fact]
    public void OneWorker_RunsTheWorkOnTheCallingThreadAlone()
    {
        using OrbWorkers workers = OrbWorkers.Create(1);
        Thread? thread = null;
        workers.Run(part => thread = part == 0 ? Thread.CurrentThread : null);

        thread.Should().BeSameAs(Thread.CurrentThread);
    }

    [Fact]
    public void APartsFailure_IsThrownOnceEveryPartHasEnded()
    {
        using OrbWorkers workers = OrbWorkers.Create(3);
        int ended = 0;
        Action failing = () => workers.Run(part =>
        {
            _ = Interlocked.Increment(ref ended);
            if (part == 2)
            {
                throw new InvalidOperationException(Why);
            }
        });

        failing.Should().Throw<InvalidOperationException>().WithMessage(Why);
        ended.Should().Be(3);
        int after = 0;
        workers.Run(_ => Interlocked.Increment(ref after));
        after.Should().Be(3, "the workers go on after a failure");
    }

    [Fact]
    public void PlacesMovedInParts_EachWithItsOwnScratch_AreTheSameAsMovedTogether()
    {
        const double Reach = OrbParticles.CrustRadius + 2;
        OrbRig rig = OrbMotion.Stored.Core;
        OrbRigField field = OrbRigField.Create(rig, Reach);
        field.Take([.. Enumerable.Range(0, rig.ControlRest.Length).Select(at => Math.Sin(at * 0.731) * 0.9)]);
        const int Count = 1003;
        float[] x = [.. Enumerable.Range(0, Count).Select(at => (float)(Reach * 1.3 * Math.Sin(at * 1.618)))];
        float[] y = [.. Enumerable.Range(0, Count).Select(at => (float)(Reach * 1.3 * Math.Cos(at * 2.414)))];
        float[] z = [.. Enumerable.Range(0, Count).Select(at => (float)(Reach * 1.3 * Math.Sin((at * 0.577) + 1)))];
        float[] wx = [.. x];
        float[] wy = [.. y];
        float[] wz = [.. z];
        field.Move(wx, wy, wz, 1);

        int[] cuts = [0, 96, 101, 512, 990, Count];
        for (int cut = 0; cut + 1 < cuts.Length; cut++)
        {
            int from = cuts[cut];
            int length = cuts[cut + 1] - from;
            field.Move(x.AsSpan(from, length), y.AsSpan(from, length), z.AsSpan(from, length), 1, new OrbRigField.Scratch());
        }

        x.Should().Equal(wx);
        y.Should().Equal(wy);
        z.Should().Equal(wz);
    }

    [Fact]
    public void RibbonsBuiltInParts_GatheredInOrder_AreTheSameAsBuiltTogether()
    {
        // Each part's ribbons held (OrbStrips) and gathered in the parts' order give the same strips, in the same batches,
        // as one thread building every ribbon straight into the frame's: with and without a jerk.
        const int Places = OrbFog.Places;
        const int MostCuts = 64;
        OrbFog fog = OrbFog.Create(OrbMotion.Stored);
        fog.MoveToTick(10 * OrbOpening.FramesPerSecond, faster: false);
        OrbScene.FogPlaces places = OrbTakeTests.FixedScene(fog);
        var centre = new SKPoint(280, 280);
        OrbSlices jerked = new OrbSlices(OrbJerk.Of(new OrbDegradedLook(1, 3, 0.2), 1), centre, 9).Worked(new SKPoint[512], 560);
        foreach (OrbSlices slices in new[] { new OrbSlices(null, centre, 9), jerked })
        {
            var look = new OrbScene.RibbonLook(0.9, 1.3, slices.Cutting ? 1 : 0, 0.05f, LeaveOut: true);
            OrbLines together = OrbLines.Create(fog.MostAlive * 64, Places, MostCuts);
            OrbLines gathered = OrbLines.Create(fog.MostAlive * 64, Places, MostCuts);
            OrbStrips[] parts = [.. Enumerable.Range(0, 3).Select(_ => OrbStrips.Create(Places, (fog.Count / 3) + 1, MostCuts))];
            for (int particle = 0; particle < fog.Count; particle++)
            {
                double light = 0.45 * (0.05 + (0.95 * ((particle * 0.618) % 1)));
                OrbScene.AddRibbon(together, slices, places, look, particle * Places, fog.Age(particle), fog.Id(particle), light);
                OrbScene.AddRibbon(parts[particle * parts.Length / fog.Count], slices, places, look, particle * Places, fog.Age(particle), fog.Id(particle), light);
            }

            foreach (OrbStrips part in parts)
            {
                gathered.Add(part);
            }

            gathered.Count.Should().Be(together.Count).And.BeGreaterThan(fog.Count - 1);
            OrbLines.Gathering[] expected = together.Gathered();
            OrbLines.Gathering[] actual = gathered.Gathered();
            actual.Should().HaveCount(expected.Length);
            for (int batch = 0; batch < expected.Length; batch++)
            {
                actual[batch].Positions.Should().Equal(expected[batch].Positions);
                actual[batch].Colors.Should().Equal(expected[batch].Colors);
                actual[batch].Indices.Should().Equal(expected[batch].Indices);
            }
        }
    }

    [Fact]
    public void AShareHoldsItsMostStrips_EachCutItsMostTimes_InTheRoomMadeForIt()
    {
        // The worst frame for one worker's share: every strip it may build, each with its most places, zigzagging across a
        // jerk's slices so each takes its most cuts. The room made once holds them all, exactly full.
        const int Places = 10;
        const int Strips = 5;
        const int MostCuts = 4;
        OrbSlices slices = new OrbSlices(OrbJerk.Of(new OrbDegradedLook(1, 3, 0.2), 1), new SKPoint(280, 280), 9).Worked(new SKPoint[512], 560);
        SKPoint[] ends = AcrossManySlices(slices);
        OrbStrips share = OrbStrips.Create(Places, Strips, MostCuts);
        for (int strip = 0; strip < Strips; strip++)
        {
            share.Begin(slices);
            for (int place = 0; place < Places; place++)
            {
                share.Put(ends[place % 2], 1, SKColors.White);
            }

            share.End();
        }

        share.Lengths.Length.Should().Be(Strips * (MostCuts + 1), "each strip took its most cuts, each cut adding one piece");
        share.Edges.Length.Should().Be(Strips * (Places + (2 * MostCuts)) * 2, "each cut adds two places of two vertices, and the room is full");
        FluentActions.Invoking(() =>
        {
            share.Begin(slices);
            share.Put(ends[0], 1, SKColors.White);
            share.Put(ends[1], 1, SKColors.White);
            share.End();
        }).Should().Throw<InvalidOperationException>("a strip past the most the share was made for has no room");
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(7)]
    public void TheSplitFog_DrawsTheSameFramesAsOneThread(int workers)
    {
        // One thread's fog is the reference: the split fog's frames are the same pixels, idle and faster, Degraded's jerk
        // and amber, and the boot's jitter.
        using OrbScene alone = OrbScene.Create(Surface);
        using OrbScene split = OrbScene.Create(Surface, workers);
        using SKSurface one = Surface(Size, Size);
        using SKSurface many = Surface(Size, Size);
        var slot = SKRect.Create(Size, Size);
        int frames = 0;
        foreach (Shown shown in Poses())
        {
            byte[] expected = Drawn(alone, one, shown.Seconds, slot, shown.Pose);
            byte[] drawn = Drawn(split, many, shown.Seconds, slot, shown.Pose);
            drawn.Should().Equal(expected, $"the frame at {shown.Seconds:0.000} s is the same with {workers} workers");
            frames++;
        }

        frames.Should().BeGreaterThan(40);
    }

    [Fact]
    public void TheSplitFog_KeepsTheSameFogAsOneThread()
    {
        using OrbScene alone = OrbScene.Create(Surface);
        using OrbScene split = OrbScene.Create(Surface, 4);
        using var nothing = new SKNoDrawCanvas(Size, Size);
        var slot = SKRect.Create(Size, Size);
        OrbPose idle = OrbPose.AtRest(OrbLook.Idle);
        alone.Draw(nothing, 12.5, slot, idle);
        split.Draw(nothing, 12.5, slot, idle);

        split.Fog.Count.Should().Be(alone.Fog.Count).And.BePositive();
        split.Fog.Tick.Should().Be(alone.Fog.Tick);
    }

    // Two scene points whose slices lie many slice edges apart, along the jerk's own direction across its slices.
    private static SKPoint[] AcrossManySlices(in OrbSlices slices)
    {
        SKPoint centre = new(280, 280);
        SKPoint alongX = new(260, 0);
        SKPoint alongY = new(0, 260);
        SKPoint way = Math.Abs(slices.Across(centre + alongX) - slices.Across(centre - alongX)) > Math.Abs(slices.Across(centre + alongY) - slices.Across(centre - alongY)) ? alongX : alongY;
        return [centre - way, centre + way];
    }

    private static SKSurface Surface(int width, int height) => SKSurface.Create(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));

    private static byte[] Drawn(OrbScene scene, SKSurface surface, double seconds, SKRect slot, in OrbPose pose)
    {
        surface.Canvas.Clear(SceneDrawing.Ground);
        scene.Draw(surface.Canvas, seconds, slot, pose);
        surface.Flush();
        using SKImage image = surface.Snapshot();
        using SKPixmap pixels = image.PeekPixels();
        return pixels.GetPixelSpan().ToArray();
    }

    // The boot's start, with its jitter, then idle, faster and Degraded.
    private static IEnumerable<Shown> Poses()
    {
        BootShow show = BootShow.Create();
        show.Ready(1);
        for (int frame = 0; frame < 240; frame += 8)
        {
            yield return new Shown(frame * Frame, show.Advance(frame * Frame, anyDown: false));
        }

        OrbPose idle = OrbPose.AtRest(OrbLook.Idle);
        for (int frame = 0; frame < 6; frame++)
        {
            double seconds = 20 + (frame * 0.3);
            yield return new Shown(seconds, idle);
            yield return new Shown(seconds + 0.1, idle with { Faster = true });
            yield return new Shown(seconds + 0.2, idle with { Degraded = new OrbDegradedLook(1, 3, 0.5) });
        }
    }

    // A frame to draw: its time and pose.
    private sealed record Shown(double Seconds, OrbPose Pose);
}
