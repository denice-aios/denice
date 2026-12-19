// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Frames;
using FluentAssertions;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// A showing's stored motion on every OS (<see cref="OrbShowingBeats"/>): the core's graph gathers from every shared keyframe
/// of the idle ring along a chain to the figure keyframe, holds it back to itself and releases it to the ring, each a whole number
/// of shared keyframes, while the shell's graph keeps only its own ring; the stored looks gather the morph in and release it
/// out; and the stored figure tracks change one figure into the next, flip a logo's coin half a turn and sway a held text
/// by a few degrees, from still. Nothing of it is worked out as it plays.
/// </summary>
public sealed class OrbShowingMotionTests
{
    [Fact]
    public void TheCoreGathersFromEverySharedRingKeyframe_IntoTheFigure_HoldsIt_AndReleasesItToTheRing()
    {
        OrbGraph graph = OrbMotion.Stored.Graph;
        OrbEdge[] edges = graph.Edges.ToArray();
        int[] ring = [.. edges.Where(edge => edge.Clip == OrbClip.Idle).Select(edge => edge.From)];
        int hold = graph.FindEdge(OrbClip.Hold);
        int figure = edges[hold].From;

        edges[hold].To.Should().Be(figure, "the hold returns to the figure keyframe");
        for (int offset = 0; offset < ring.Length; offset++)
        {
            Chain gather = Follow(graph, OrbClip.Gather, ring[offset]);
            gather.Should().Be(
                offset % OrbGraph.SharedEvery == 0 ? new Chain(OrbShowingBeats.GatherSteps, figure) : new Chain(0, ring[offset]),
                "every shared ring keyframe gathers into the figure in the same steps, from where the walk is shared");
        }

        Chain release = Follow(graph, OrbClip.Release, figure);
        release.Steps.Should().Be(OrbShowingBeats.ReleaseSteps);
        release.End.Should().Be(ring[0], "the release ends on the idle ring's first keyframe, a shared one");
        (OrbShowingBeats.GatherSteps % OrbGraph.SharedEvery).Should().Be(0, "a gather begun on a shared keyframe forms on one");
        (OrbShowingBeats.ReleaseSteps % OrbGraph.SharedEvery).Should().Be(0);
        (OrbShowingBeats.ChangeSteps % OrbGraph.SharedEvery).Should().Be(0);
        (OrbShowingBeats.FlipSteps % OrbGraph.SharedEvery).Should().Be(0);
        OrbMotion.Stored.ShellGraph.Edges.ToArray().Should().OnlyContain(edge => edge.Clip <= OrbClip.Idle, "the shell keeps walking its own ring");
    }

    [Fact]
    public void TheJitterGoesIntoTheFigure_FromTheKeyframeTheMarkHasLeftBy_InAGathersSteps_WithNoNewKeyframe()
    {
        OrbGraph graph = OrbMotion.Stored.Graph;
        OrbEdge[] edges = graph.Edges.ToArray();
        int figure = edges[graph.FindEdge(OrbClip.Hold)].From;
        OrbEdge jitter = edges[graph.FindEdge(OrbClip.JitterToStart)];
        OrbEdge handoff = edges[graph.FindEdge(OrbClip.JitterToFigure)];

        edges.Count(edge => edge.Clip == OrbClip.JitterToFigure).Should().Be(1);
        Follow(graph, OrbClip.JitterToStart, jitter.From).Steps.Should().BeGreaterThan(2);
        handoff.From.Should().Be(edges[graph.FindEdge(OrbClip.JitterToStart) + 1].To, "the jitter's second keyframe: the mark has left by it");
        Follow(graph, OrbClip.Gather, handoff.To).Should().Be(new Chain(OrbShowingBeats.GatherSteps - 1, figure), "one step onto a gather chain, the gather's steps in all");
        OrbLook start = OrbMotion.Stored.Opening.Look(OrbClip.JitterToFigure, 0);
        start.Core.Should().BeApproximately(BootShow.LookAt(BootShow.OpenFrom).Core, 1e-6, "it starts from the jitter's look as the mark has left");
        OrbMotion.Stored.Opening.Look(OrbClip.JitterToFigure, OrbShowingBeats.GatherSeconds).Morph.Should().Be(1);
    }

    [Fact]
    public void TheStoredLooks_GatherTheFigureIn_HoldIt_AndReleaseItOut_OnTheIdleOrb()
    {
        OrbOpening opening = OrbMotion.Stored.Opening;

        opening.Look(OrbClip.Gather, 0).Morph.Should().Be(0);
        opening.Look(OrbClip.Gather, OrbShowingBeats.GatherSeconds).Morph.Should().Be(1);
        opening.Look(OrbClip.Hold, 3).Morph.Should().Be(1);
        opening.Look(OrbClip.Release, 0).Morph.Should().Be(1);
        opening.Look(OrbClip.Release, OrbShowingBeats.ReleaseSeconds).Morph.Should().Be(0);
        foreach (OrbClip clip in new[] { OrbClip.Gather, OrbClip.Hold, OrbClip.Release })
        {
            OrbLook look = opening.Look(clip, 0.3);
            look.Radius.Should().BeApproximately(OrbLook.Idle.Radius, 1e-6, "the figure shows on the idle orb");
            look.Core.Should().Be(0);
        }
    }

    [Fact]
    public void TheFigureTracks_ChangeFlipAndSway_AreStoredAndPlayedBack()
    {
        OrbOpening opening = OrbMotion.Stored.Opening;

        opening.Change(0).Should().Be(0);
        opening.Change(OrbShowingBeats.ChangeSeconds / 2).Should().BeApproximately(0.5, 0.05);
        opening.Change(OrbShowingBeats.ChangeSeconds + 1).Should().Be(1);
        opening.Flip(0).Should().Be(0);
        opening.Flip(OrbShowingBeats.FlipSeconds + 1).Should().BeApproximately(OrbShowingBeats.FlipTurns, 1e-6, "a flip ends with the coin's back to the viewer");
        opening.Sway(0).Should().Be(0, "a text starts its sway still");
        double most = Enumerable.Range(0, 1000).Max(frame => Math.Abs(opening.Sway(frame / 60.0)));
        most.Should().BeApproximately(OrbShowingBeats.SwayDegrees * Math.PI / 180, 1e-3, "a few degrees each way");
        opening.Sway(OrbShowingBeats.SwaySeconds).Should().BeApproximately(opening.Sway(0), 1e-6, "one stored sway plays over and over");
    }

    // The steps from a keyframe along a clip's chain, and the keyframe the chain ends on.
    private static Chain Follow(OrbGraph graph, OrbClip clip, int from)
    {
        int steps = 0;
        int at = from;
        while (graph.TryFindEdge(clip, at, out int edge) && steps < 100)
        {
            at = graph.Edges[edge].To;
            steps++;
        }

        return new Chain(steps, at);
    }

    private sealed record Chain(int Steps, int End);
}
