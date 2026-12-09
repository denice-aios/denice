// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Frames;
using FluentAssertions;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The orb's take (on every OS): the coin turns exactly twice, at least once a second, with stillness before and after;
/// the core and fog layer and the shell layer each walk their own keyframes and are overlaid only when drawn; the walk is
/// the same every time; every other keyframe is shared with Degraded; and the coin is the AAIE mark split into its parts.
/// </summary>
public sealed class OrbTakeTests
{
    private const double Frame = 1.0 / OrbOpening.FramesPerSecond;

    [Fact]
    public void TheCoinTurnsExactlyTwice_AtLeastOnceASecond_StillBeforeAndAfter_OnTheKeyframes()
    {
        // Tim: "it was supposed to rotate atleast 1 full rotation a second, I want 2 full rotations in the scene and space
        // on both sides with no rotation."
        OrbMotion motion = OrbMotion.Stored;
        double[] turns = [.. BootTurns(motion)];
        int first = Array.FindIndex(turns, turn => turn > 1e-9);
        int last = Array.FindIndex(turns, turn => turn >= OrbMotionBake.LogoTurns - 1e-9);

        turns[^1].Should().Be(OrbMotionBake.LogoTurns, "two full turns, no more and no fewer");
        first.Should().BeGreaterThan(0, "still before the turns");
        last.Should().BeLessThan(turns.Length - 1, "still after the turns");
        turns[..first].Should().AllSatisfy(turn => turn.Should().Be(0));
        turns[last..].Should().AllSatisfy(turn => turn.Should().Be(OrbMotionBake.LogoTurns));
        double perSecond = OrbMotionBake.LogoTurns / ((last - first + 1) * Frame);
        perSecond.Should().BeGreaterThanOrEqualTo(1, "at least one full turn a second");
        for (int frame = first; frame <= last; frame++)
        {
            (turns[frame] - turns[frame - 1]).Should().BeApproximately(perSecond * Frame, 1e-6, "an even pace while turning");
        }

        ((first - 1) % OrbGraph.KeyFrames).Should().Be(0, "the turns start on a keyframe");
        (last % OrbGraph.KeyFrames).Should().Be(0, "and end on one");
    }

    [Fact]
    public void TheCoreAndFogLayer_AndTheShellLayer_WalkTheirOwnKeyframes_OverlaidOnlyWhenDrawn()
    {
        // Tim: "you know we have to be able to control the core and fog (like logo) with the shell doing it's spin and
        // work, right?  They must be overlayable."
        OrbMotion motion = OrbMotion.Stored;
        motion.ShellGraph.Should().NotBeSameAs(motion.Graph);
        int coreRing = motion.Graph.Edges.ToArray().Count(edge => edge.Clip == OrbClip.Idle);
        int shellRing = motion.ShellGraph.Edges.ToArray().Count(edge => edge.Clip == OrbClip.Idle);
        shellRing.Should().NotBe(coreRing, "the two rings are their own lengths, so together they repeat far less often");

        BootShow show = BootShow.Create();
        show.Ready(0);
        var pairs = new HashSet<(int Core, int Shell)>();
        for (int frame = 0; frame < 3600; frame += OrbGraph.KeyFrames)
        {
            OrbPose pose = show.Advance((frame * Frame) + (Frame / 2));
            if (motion.Graph.Edges[pose.Edge].Clip == OrbClip.Idle)
            {
                pairs.Add((pose.Edge, pose.ShellEdge));
            }
        }

        pairs.Should().HaveCount(coreRing * shellRing / Gcd(coreRing, shellRing), "each pair of steps is overlaid, though neither layer stores the other's");
        motion.Write().Length.Should().BeLessThan(2_200_000, "each layer is stored once: the bytes are their sum, never their product");
    }

    [Fact]
    public void TheWalkIsTheSameEveryTime_AndEveryOtherKeyframeIsShared()
    {
        OrbPose[] once = [.. Walk()];
        OrbPose[] again = [.. Walk()];
        again.Should().Equal(once, "the stored motion plays the same every time");
        OrbMotionBake.Bake().Write().Should().Equal(OrbMotion.Stored.Write(), "the bake is the same every time, and is what is stored");
        OrbGraph.SharedEvery.Should().Be(2);
    }

    [Fact]
    public void TheCoin_IsTheMarkSplitIntoItsPartsAsCurveOutlines_GivenDepth_EachWithItsOwnTransparency()
    {
        // Tim: "we need the logo really split up into it's parts to provide a 3D (think coin) shape.  That way it can
        // rotate."
        IReadOnlyList<ShapeObject> parts = OrbCoin.Aaie.Parts;
        parts.Should().HaveCountGreaterThanOrEqualTo(12, "the body, the spine, the crown, the five leaves and the five icons");
        parts.Should().AllSatisfy(part => part.Depth.Kind.Should().Be(ShapeDepthKind.Extrude));
        parts.Where(part => !string.Equals(part.Name, "coin-body", StringComparison.Ordinal)).Should().AllSatisfy(part => part.Base.Kind.Should().Be(ShapeKind.Symbol, "each part is its curve outlines, with their holes"));
        parts.Should().AllSatisfy(part => part.Material.Opacity.Should().BeInRange(0, 1));
        parts.Select(part => part.Material.Kind).Distinct().Should().Contain([ShapeMaterialKind.Glow, ShapeMaterialKind.Solid]);
    }

    private static IEnumerable<double> BootTurns(OrbMotion motion)
    {
        OrbEdge[] edges = motion.Graph.Edges.ToArray();
        yield return 0;
        foreach (int edge in Enumerable.Range(0, edges.Length).Where(edge => edges[edge].Clip is OrbClip.LeadIn or OrbClip.Loop or OrbClip.JitterToStart))
        {
            for (int frame = 1; frame <= OrbGraph.KeyFrames; frame++)
            {
                yield return motion.LogoTurn(edge, frame * Frame);
            }
        }
    }

    private static IEnumerable<OrbPose> Walk()
    {
        BootShow show = BootShow.Create();
        show.Ready(1);
        for (int frame = 0; frame < 900; frame++)
        {
            yield return show.Advance(frame * Frame, anyDown: frame is > 400 and < 500);
        }
    }

    private static int Gcd(int a, int b) => b == 0 ? a : Gcd(b, a % b);
}
