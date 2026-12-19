// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Frames;
using FluentAssertions;
using SkiaSharp;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The orb's fog played from its stored lanes on every OS: the fog at a tick of the frame clock is the same however it got
/// there; its pose repeats every idle ring while every particle moves on along its lane at each keyframe and takes its
/// whole trip; every lane starts at the core and ends at the crust, on knots that every keyframe falls on; the ring holds
/// about as many particles as the flow it was baked from; Degraded's shared keyframes fall on the same frames of every
/// ring and leave the fog as it is; reading the stored knots back is the same many at a time as one by one; and a frame
/// allocates nothing.
/// </summary>
public sealed class OrbFogTests
{
    private const int Ring = OrbFogLanes.RingFrames;
    private const int Second = OrbOpening.FramesPerSecond;

    // The types every fog frame runs through: a compilation of one of their methods while frames are measured means the
    // path has not settled.
    private static readonly string[] FogPath = [typeof(OrbFog).FullName!, typeof(OrbFogLanes).FullName!, typeof(OrbPacked).FullName!];

    [Fact]
    public void TheFogAtATickIsTheSameSteppedFrameByFrameJumpedOrWoundBack()
    {
        OrbFog stepped = OrbFog.Create(OrbMotion.Stored);
        for (long tick = 0; tick <= 3 * Second; tick++)
        {
            stepped.MoveToTick(tick, faster: false);
        }

        OrbFog jumped = OrbFog.Create(OrbMotion.Stored);
        jumped.MoveToTick(3 * Second, faster: false);
        OrbFog back = OrbFog.Create(OrbMotion.Stored);
        back.MoveToTick(20 * Second, faster: true);
        back.MoveToTick(3 * Second, faster: false);

        foreach (OrbFog other in new[] { jumped, back })
        {
            Pose(other).Should().Equal(Pose(stepped), "every particle's place comes from its lane and the clock alone");
            Landings(other).Should().Equal(Landings(stepped), "the crust is fed by the same landings");
            other.Drive().Should().Be(stepped.Drive(), "the core's push is the ring's, at the clock's frame");
        }
    }

    [Fact]
    public void ThePoseRepeatsEveryRingWhileEveryParticleMovesOnAtEachKeyframe()
    {
        OrbFog fog = OrbFog.Create(OrbMotion.Stored);
        foreach (bool faster in new[] { false, true })
        {
            for (long key = 0; key < OrbMotionBake.IdleKeys; key++)
            {
                long tick = (7 * Second) + (key * OrbGraph.KeyFrames);
                fog.MoveToTick(tick, faster);
                float[] pose = Pose(fog);
                OnItsWay[] now = Particles(fog);
                fog.MoveToTick(tick + Ring, faster);
                Pose(fog).Should().Equal(pose, "the fog's pose repeats every ring of the idle ring's keyframes");

                fog.MoveToTick(tick + OrbGraph.KeyFrames, faster);
                OnItsWay[] next = Particles(fog);
                OrbFogLanes lanes = fog.Lanes;
                foreach (OnItsWay particle in now.Where(particle => particle.Age + OrbGraph.KeyFrames < lanes.TakenAge(particle.Lane)))
                {
                    next.Should().Contain(particle with { Age = particle.Age + OrbGraph.KeyFrames }, "each particle moves on along its lane at the next keyframe and keeps going to the crust");
                }

                int setOut = lanes.Births.ToArray().Count(birth => (birth - (tick + OrbGraph.KeyFrames)) % Ring is > -OrbGraph.KeyFrames and <= 0);
                next.Count(particle => particle.Age < OrbGraph.KeyFrames).Should().Be(setOut, "and the one behind takes its place: each lane sends a new particle out at its own frame of every ring");
            }
        }
    }

    [Fact]
    public void EveryLaneStartsAtTheCoreEndsAtTheCrustAndEveryKeyframeFallsOnAKnot()
    {
        (OrbGraph.KeyFrames % OrbFogLanes.KnotFrames).Should().Be(0, "every keyframe falls on a knot");
        (Ring % OrbGraph.KeyFrames).Should().Be(0);
        foreach (OrbFogLanes lanes in new[] { OrbMotion.Stored.Fog })
        {
            float[] knots = OrbPacked.Widened(lanes.Knots, lanes.Scale);
            for (int lane = 0; lane < lanes.Count; lane++)
            {
                (lanes.Births[lane] % OrbFogLanes.KnotFrames).Should().Be(0);
                Radius(knots, lanes.Start(lane)).Should().BeInRange(0.19, 1.01, "a particle sets out from the very centre, the feeding heart");
                Radius(knots, lanes.Start(lane) + lanes.Lengths[lane] - 1).Should().BeGreaterThanOrEqualTo(OrbFlow.Taken - 0.01, "and the crust takes it in only when it reaches the crust");
                ((double)lanes.TakenAge(lane) / Second).Should().BeInRange(2.4, 4.8, "core to crust takes about 2.5 to 4.5 seconds");
            }
        }
    }

    [Fact]
    public void TheRingHoldsAboutAsManyParticlesAsTheFlowItWasBakedFrom()
    {
        OrbFog fog = OrbFog.Create(OrbMotion.Stored);
        OrbFlow flow = OrbFlow.Create();
        double fogCount = 0;
        double flowCount = 0;
        for (long tick = 40 * Second; tick < (40 * Second) + Ring; tick += 5)
        {
            fog.MoveToTick(tick, faster: false);
            flow.MoveToTick(tick, faster: false);
            fogCount += fog.Count;
            flowCount += Enumerable.Range(0, OrbFlow.Count).Count(flow.Alive);
        }

        (fogCount / flowCount).Should().BeInRange(0.9, 1.1, "a ring of lanes is the particles that set out in an average ring of the flow");
        fog.MostAlive.Should().BeGreaterThanOrEqualTo(fog.Count);
    }

    [Fact]
    public void DegradedSharedKeyframesFallOnTheSameRingFramesAndLeaveTheFogAsItIs()
    {
        (Ring % (OrbGraph.KeyFrames * OrbGraph.SharedEvery)).Should().Be(0, "a shared keyframe is the same frame of every ring, so Degraded comes in and out over the same fog poses");
        using OrbScene scene = OrbScene.Create((width, height) => SKSurface.Create(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul)));
        using var nothing = new SKNoDrawCanvas(300, 300);
        var slot = SKRect.Create(300, 300);
        double shared = (double)(5 * Ring) / Second;
        OrbPose idle = OrbPose.AtRest(OrbLook.Idle);

        scene.Draw(nothing, shared, slot, idle);
        float[] normal = Pose(scene.Fog);
        scene.Draw(nothing, shared, slot, idle with { Degraded = new OrbDegradedLook(1, 3, 0.5) });

        Pose(scene.Fog).Should().Equal(normal, "Degraded is a modifier on the same fog: amber and the jerk, no other motion");
    }

    [Fact]
    public void KnotsReadBackManyAtATimeAsOneByOne()
    {
        short[] steps = [.. Enumerable.Range(0, 77).Select(at => (short)((at * 977) - 30000))];
        float[] values = OrbPacked.Widened(steps, 0.25f);

        values.Should().Equal(steps.Select(step => step * 0.25f), "the vector instructions and the tail agree");
        OrbWide.Of([1.5, -3, 0.25]).Values.ToArray().Should().Equal([1.5f, -3f, 0.25f], (a, b) => Math.Abs(a - b) < 3.0 / OrbPacked.Wide);
    }

    [Fact]
    public void LanesThatDoNotLineUpAreRefused()
    {
        OrbFogLanes lanes = OrbMotion.Stored.Fog;
        int[] births = lanes.Births.ToArray();
        births[0] = 1;

        FluentActions.Invoking(() => OrbFogLanes.Create(lanes.Scale, lanes.Knots.ToArray(), lanes.Lengths.ToArray(), births, lanes.Strays.ToArray(), lanes.Steps.ToArray(), lanes.Push.ToArray()))
            .Should().Throw<InvalidDataException>().WithMessage("*do not line up*");
        FluentActions.Invoking(() => OrbFogLanes.FromChanges(lanes.Scale, lanes.Lengths.ToArray(), lanes.Births.ToArray(), lanes.Strays.ToArray(), lanes.Steps.ToArray(), lanes.Firsts(), lanes.Changes()[..^1], lanes.Push.ToArray()))
            .Should().Throw<InvalidDataException>().WithMessage("*do not line up*");
        OrbFogLanes.FromChanges(lanes.Scale, lanes.Lengths.ToArray(), lanes.Births.ToArray(), lanes.Strays.ToArray(), lanes.Steps.ToArray(), lanes.Firsts(), lanes.Changes(), lanes.Push.ToArray())
            .Knots.ToArray().Should().Equal(lanes.Knots.ToArray(), "the file's changes from knot to knot read back every knot exactly");
    }

    [Fact]
    public void AFogFrameAllocatesNothing()
    {
        OrbFog fog = OrbFog.Create(OrbMotion.Stored);
        float[][] trail = [.. Enumerable.Range(0, OrbFogLanes.Channels).Select(_ => new float[OrbFog.Places])];
        using var evidence = AllocationEvidence.Start("frame", Second, FogPath);

        // One full untimed second of frames first, so the runtime's one-time work on the frame's path is not counted as a
        // frame's: a first call (seen on Windows Arm when this test ran first in its process), and the on-stack replacement
        // and tier-up compiles of MoveToTick and of this method, which run on this thread once their loops have run long
        // enough (issue #240: 7712 bytes in one measured second on linux-x64).
        for (long tick = (9 * Second) + 1; tick <= 10 * Second; tick++)
        {
            Frame(fog, tick, trail);
        }

        // Each frame's own allocation goes into the evidence's preallocated array, so measuring it allocates nothing.
        long[] frames = evidence.BeginWindow();
        long before = GC.GetAllocatedBytesForCurrentThread();
        long last = before;
        for (int frame = 0; frame < frames.Length; frame++)
        {
            Frame(fog, (10 * Second) + 1 + frame, trail);
            long now = GC.GetAllocatedBytesForCurrentThread();
            frames[frame] = now - last;
            last = now;
        }

        long allocated = last - before;
        evidence.EndWindow(allocated);
        allocated.Should().Be(0, "every buffer is kept from frame to frame; the bytes per frame and the runtime's events in the measured second:\n{0}", allocated == 0 ? string.Empty : evidence.Describe());
    }

    // One frame: the fog moved to its tick in the faster mode and every particle's ribbon read.
    private static void Frame(OrbFog fog, long tick, float[][] trail)
    {
        fog.MoveToTick(tick, faster: true);
        for (int particle = 0; particle < fog.Count; particle++)
        {
            fog.Trail(particle, trail[0], trail[1], trail[2], trail[3]);
        }
    }

    private static double Radius(float[] knots, int knot)
    {
        int at = knot * OrbFogLanes.Channels;
        return Math.Sqrt((knots[at] * knots[at]) + (knots[at + 1] * knots[at + 1]) + (knots[at + 2] * knots[at + 2]));
    }

    // Every particle's lane and age, in the fog's order.
    private static OnItsWay[] Particles(OrbFog fog) => [.. Enumerable.Range(0, fog.Count).Select(particle => new OnItsWay(fog.Lane(particle), fog.Age(particle)))];

    // Every particle's ribbon, one after another: the fog's pose, x, y, z and the width at each place.
    private static float[] Pose(OrbFog fog)
    {
        const int Places = OrbFog.Places;
        float[] pose = new float[fog.Count * Places * OrbFogLanes.Channels];
        for (int particle = 0; particle < fog.Count; particle++)
        {
            Span<float> ribbon = pose.AsSpan(particle * Places * OrbFogLanes.Channels, Places * OrbFogLanes.Channels);
            fog.Trail(particle, ribbon[..Places], ribbon[Places..(2 * Places)], ribbon[(2 * Places)..(3 * Places)], ribbon[(3 * Places)..]);
        }

        return pose;
    }

    private static long[] Landings(OrbFog fog)
    {
        long[] ticks = new long[fog.Landings];
        for (int landing = 0; landing < fog.Landings; landing++)
        {
            fog.Landing(landing, out ticks[landing]);
        }

        return ticks;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    private readonly record struct OnItsWay(int Lane, int Age);
}
