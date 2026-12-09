// Copyright (c) Denice.ai. All rights reserved.

using System.Numerics;
using Denice.Desktop.Audio;
using Denice.Desktop.Frames;
using FluentAssertions;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The fog stored as keyframes and routes (<see cref="OrbFog"/>) on every OS: the play at a frame is the same however it
/// got there, so the same walk draws the same frames; the fog's pose repeats every ring of the idle keyframes while each
/// particle takes its whole trip; every lane leaves the core and lands on the crust; its keyframes are stored exactly and
/// its routes, made from the shared motions, stay within a fraction of a pixel of the flow they were baked from; the
/// shared keyframes where Degraded goes in and out are keyframes of the fog's ring; and a bank of shared motions carries
/// the wanders it was fitted to.
/// </summary>
public sealed class OrbFogTests
{
    private const int Second = OrbOpening.FramesPerSecond;

    [Fact]
    public void TheFogAtAFrameIsTheSameMovedFrameByFrameOrRebuiltAtOnce()
    {
        OrbFog fog = OrbMotion.Stored.Fog;
        foreach (bool faster in new[] { false, true })
        {
            OrbFogPlay stepped = OrbFogPlay.Create(fog);
            for (long tick = 0; tick <= 7 * Second; tick++)
            {
                stepped.MoveToTick(tick, faster);
            }

            OrbFogPlay jumped = OrbFogPlay.Create(fog);
            jumped.MoveToTick(7 * Second, faster);
            OrbFogPlay back = OrbFogPlay.Create(fog);
            back.MoveToTick(20 * Second, !faster);
            back.MoveToTick(7 * Second, faster);

            foreach (OrbFogPlay other in new[] { jumped, back })
            {
                other.Head.Should().Be(stepped.Head);
                Living(other).Should().Equal(Living(stepped), "every place comes from the stored lanes, the mode and the frame");
                Enumerable.Range(0, other.Count).Select(other.Alive).Should().Equal(Enumerable.Range(0, stepped.Count).Select(stepped.Alive));
                Landings(other).Should().Equal(Landings(stepped), "the crust is fed by the same landings");
                other.Drive().Should().Be(stepped.Drive());
            }
        }
    }

    [Fact]
    public void TheFogsPoseRepeatsEveryRingOfTheIdleKeyframes()
    {
        OrbFog fog = OrbMotion.Stored.Fog;
        OrbFogPlay play = OrbFogPlay.Create(fog);
        foreach (long frame in new long[] { 300, 430, 437 })
        {
            play.MoveToTick(frame, faster: false);
            Vector4[] pose = Heads(play);
            double drive = play.Drive();
            play.MoveToTick(frame + OrbFog.RingFrames, faster: false);

            Heads(play).Should().Equal(pose, "the particles are interchangeable: the one behind takes each one's place");
            play.Drive().Should().Be(drive);
            pose.Length.Should().BeInRange(3000, 4000, "about as many particles are on their way as the flow keeps");
        }

        OrbFog.RingFrames.Should().Be(OrbMotionBake.IdleKeys * OrbGraph.KeyFrames, "the ring is the idle ring of ten keyframes");
    }

    [Fact]
    public void EveryLaneLeavesTheCoreAndLandsOnTheCrustOnItsWholeTrip()
    {
        foreach (OrbFogLanes lanes in new[] { OrbMotion.Stored.Fog.Lanes, OrbMotion.Stored.Fog.FasterLanes })
        {
            for (int lane = 0; lane < lanes.Count; lane++)
            {
                Distance(lanes.Place(lane, 0)).Should().BeInRange(0.1, 1.2, "the flow is born at the very centre (the feeding heart)");
                Distance(lanes.Place(lane, lanes.Trip[lane])).Should().BeGreaterThan(OrbFlow.Taken - 0.3, "the crust takes it in only when it reaches the crust");
                ((double)lanes.Trip[lane] / Second).Should().BeInRange(2.4, 4.8, "core to crust takes about 2.5 to 4.5 seconds");
            }
        }

        OrbFogPlay play = OrbFogPlay.Create(OrbMotion.Stored.Fog);
        play.MoveToTick(0, faster: false);
        bool[] wasAlive = [.. Enumerable.Range(0, play.Count).Select(play.Alive)];
        int births = 0;
        for (long tick = 1; tick <= 3 * Second; tick++)
        {
            play.MoveToTick(tick, faster: false);
            for (int particle = 0; particle < play.Count; particle++)
            {
                if (play.Alive(particle) && !wasAlive[particle])
                {
                    play.Age(particle).Should().Be(0);
                    play.Radius(particle).Should().BeLessThan(1.2);
                    births++;
                }

                wasAlive[particle] = play.Alive(particle);
            }
        }

        births.Should().BeGreaterThan(3000, "a new particle starts down every lane every ring");
    }

    [Fact]
    public void TheKeyframesAreExactAndTheRoutesStayWithinAFractionOfAPixelOfTheFlow()
    {
        OrbFogBake.Recorded recorded = OrbFogBake.Record(faster: false);
        OrbFogLanes lanes = OrbMotion.Stored.Fog.Lanes;
        double squares = 0;
        double farthest = 0;
        long places = 0;
        lanes.Count.Should().Be(recorded.Trips.Length);
        for (int lane = 0; lane < lanes.Count; lane++)
        {
            float[] flow = recorded.Trips[lane].Places;
            for (int frame = 0; frame <= lanes.Trip[lane]; frame++)
            {
                Vector4 place = lanes.Place(lane, frame);
                var was = new Vector4(flow.AsSpan(frame * OrbFogLanes.Channels, OrbFogLanes.Channels));
                if ((lanes.Born[lane] + frame) % OrbGraph.KeyFrames == 0)
                {
                    place.Should().Be(was, "a keyframe's place is stored exactly");
                }

                double off = Vector3.Distance(new Vector3(place.X, place.Y, place.Z), new Vector3(was.X, was.Y, was.Z));
                squares += off * off;
                farthest = Math.Max(farthest, off);
                places++;
            }
        }

        // At the design's 560-point orb a unit of the orb is about 7 points.
        Math.Sqrt(squares / places).Should().BeLessThan(0.02, "the routes follow the flow to within a sixth of a point on average");
        farthest.Should().BeLessThan(0.25, "and to within two points at its sharpest corner");
    }

    [Fact]
    public void DegradedsSharedKeyframesAreKeyframesOfTheFogsRing()
    {
        BootShow show = BootShow.Create(OrbMotion.Stored, HostSound.Inviting);
        for (int frame = 0; frame <= 12 * Second; frame++)
        {
            double seconds = (double)frame / Second;
            OrbPose pose = show.Advance(seconds);
            long walked = OrbScene.WalkFrame(seconds, pose);

            walked.Should().Be(frame, "the fog plays the frame the walk through the keyframes has reached");
            if (pose.Seconds < 1e-9 && pose.Key % OrbGraph.SharedEvery == 0)
            {
                (walked % (OrbGraph.KeyFrames * OrbGraph.SharedEvery)).Should().Be(0, "Degraded goes in and out on a shared keyframe of the fog's ring");
            }
        }

        (OrbFog.RingFrames % (OrbGraph.KeyFrames * OrbGraph.SharedEvery)).Should().Be(0, "every ring starts on a shared keyframe");
    }

    [Fact]
    public void ABankOfSharedMotionsCarriesTheWandersItWasFittedTo()
    {
        const int length = 9;
        var wanders = new float[length * 40];
        for (int row = 0; row < 40; row++)
        {
            for (int at = 0; at < length; at++)
            {
                wanders[(row * length) + at] = (float)(((row % 7) - 3) * Math.Sin(Math.PI * (at + 1) / (length + 1)));
            }
        }

        OrbBasis basis = OrbBasis.Fit(wanders, length, 1);
        Span<float> weight = stackalloc float[1];
        for (int row = 0; row < 40; row++)
        {
            basis.Weigh(wanders.AsSpan(row * length, length), weight);
            for (int at = 0; at < length; at++)
            {
                basis.At(weight, at).Should().BeApproximately(wanders[(row * length) + at], 1e-5f, "one shared motion carries wanders of one shape");
            }
        }

        basis.Curves.ToArray().Sum(value => value * value).Should().BeApproximately(1, 1e-5f, "each shared motion is of unit length");
        FluentActions.Invoking(() => OrbBasis.Create(length, new float[length + 1])).Should().Throw<InvalidDataException>();
    }

    private static double Distance(Vector4 place) => new Vector3(place.X, place.Y, place.Z).Length();

    // Every living particle's newest place, sorted: the fog's pose, whichever particle stands where.
    private static Vector4[] Heads(OrbFogPlay play)
    {
        ReadOnlySpan<float> places = play.Places;
        var heads = new List<Vector4>();
        for (int particle = 0; particle < play.Count; particle++)
        {
            if (play.Alive(particle))
            {
                heads.Add(new Vector4(places.Slice(((particle * OrbFogPlay.Trail) + play.Head) * OrbFogLanes.Channels, OrbFogLanes.Channels)));
            }
        }

        return [.. heads.OrderBy(head => head.X).ThenBy(head => head.Y).ThenBy(head => head.Z).ThenBy(head => head.W)];
    }

    // Every living particle's kept places.
    private static float[] Living(OrbFogPlay play)
    {
        var living = new List<float>();
        for (int particle = 0; particle < play.Count; particle++)
        {
            if (play.Alive(particle))
            {
                living.AddRange(play.Places.Slice(particle * OrbFogPlay.Trail * OrbFogLanes.Channels, OrbFogPlay.Trail * OrbFogLanes.Channels));
            }
        }

        return [.. living];
    }

    private static long[] Landings(OrbFogPlay play)
    {
        Span<double> direction = stackalloc double[3];
        long[] ticks = new long[play.Count];
        for (int particle = 0; particle < play.Count; particle++)
        {
            ticks[particle] = play.Landed(particle, direction, out long tick) ? tick : -1;
        }

        return ticks;
    }
}
