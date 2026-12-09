// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Frames;
using FluentAssertions;
using SkiaSharp;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The fog inside the keyframes (<see cref="OrbFog"/>) on every OS: the stored fog is the same from the frame clock's time
/// alone, however the run got there; its pose at every keyframe repeats each idle ring while its light flows outward
/// between; each lane leaves the core and is taken in at the crust; and Degraded's jerk leaves the fog where it is at the
/// keyframes it shares with the normal motion.
/// </summary>
public sealed class OrbFogTests
{
    [Fact]
    public void TheFogIsTheSameFromTheClockAlone()
    {
        using OrbScene everyFrame = OrbSceneDrawing.Scene();
        using OrbScene once = OrbSceneDrawing.Scene();
        for (int frame = 0; frame < 30; frame++)
        {
            using SKBitmap passing = OrbSceneDrawing.Draw(everyFrame, 4 + (frame / 60.0), OrbPose.AtRest(OrbLook.Idle));
        }

        using SKBitmap afterFrames = OrbSceneDrawing.Draw(everyFrame, 4.5, OrbPose.AtRest(OrbLook.Idle));
        using SKBitmap straightThere = OrbSceneDrawing.Draw(once, 4.5, OrbPose.AtRest(OrbLook.Idle));
        afterFrames.Bytes.Should().Equal(straightThere.Bytes, "the fog is placed from the frame clock's time and the stored motion alone");
    }

    [Fact]
    public void TheFogsPoseAtEveryKeyframeRepeatsEachRingWhileBetweenItsRoutesVary()
    {
        OrbFog fog = OrbMotion.Stored.Fog;
        OrbFog.Ring.Should().Be(OrbMotionBake.IdleKeys * OrbGraph.KeyFrames, "the fog repeats with the idle ring of 10 keyframes");
        for (int key = 0; key < OrbMotionBake.IdleKeys; key++)
        {
            double frame = 1000 + (key * OrbGraph.KeyFrames);
            Pose(fog, frame).Should().Equal(Pose(fog, frame + OrbFog.Ring), "each particle moves a keyframe outward and the one behind takes its place");
        }

        Enumerable.Range(0, 40).Should().Contain(
            ring => !Pose(fog, 1005 + (ring * OrbFog.Ring)).SequenceEqual(Pose(fog, 1005 + ((ring + 1) * OrbFog.Ring))),
            "between keyframes each step takes one of its routes");
    }

    [Fact]
    public void EachLaneLeavesTheCoreAndIsTakenInAtTheCrust()
    {
        OrbFog fog = OrbMotion.Stored.Fog;
        fog.Lanes.Should().BeGreaterThan(1000);
        for (int lane = 0; lane < fog.Lanes; lane++)
        {
            Radius(fog.Place(lane, 0, 0)).Should().BeLessThan(2, "a particle sets off from the core");
            Radius(fog.Place(lane, 0, fog.Frames[lane] - 1)).Should().BeGreaterThan(OrbFlow.Taken - 1, "every particle, strays too, is taken in at the crust");
            (fog.Frames[lane] / (double)OrbOpening.FramesPerSecond).Should().BeInRange(2.5, 4.6, "each trip takes 2.5 to 4.5 s");
        }
    }

    [Fact]
    public void DegradedsJerkLeavesTheFogWhereItIsAtItsSharedKeyframes()
    {
        using OrbScene scene = OrbSceneDrawing.Scene();
        OrbPose idle = OrbPose.AtRest(OrbLook.Idle);
        using SKBitmap normal = OrbSceneDrawing.Draw(scene, 5, idle);
        using SKBitmap atShared = OrbSceneDrawing.Draw(scene, 5, idle with { Degraded = new OrbDegradedLook(0, 7, 0) });
        using SKBitmap between = OrbSceneDrawing.Draw(scene, 5, idle with { Degraded = new OrbDegradedLook(0, 7, 0.5) });

        atShared.Bytes.Should().Equal(normal.Bytes, "a jerk's path starts and ends on a keyframe shared with the normal motion");
        between.Bytes.Should().NotEqual(normal.Bytes);
    }

    private static float[] Pose(OrbFog fog, double frame)
    {
        var pose = new List<float>();
        for (int lane = 0; lane < fog.Lanes; lane++)
        {
            for (long born = fog.LastBorn(lane, frame); frame - born < fog.Frames[lane]; born -= OrbFog.Ring)
            {
                OrbFog.FogPlace place = fog.Place(lane, born, frame - born);
                pose.AddRange([lane, (float)(frame - born), place.X, place.Y, place.Z, place.Thickness]);
            }
        }

        return [.. pose];
    }

    private static double Radius(OrbFog.FogPlace place) =>
        Math.Sqrt((place.X * place.X) + (place.Y * place.Y) + (place.Z * place.Z));
}
