// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Desktop.Frames;
using Denice.Desktop.Recording;
using Denice.Engine;
using FluentAssertions;
using Microsoft.Extensions.Time.Testing;
using SkiaSharp;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The Degraded orb (ring.html; decided 2026-12-06 and 2026-12-07): the keyframes are 10 frames apart and Degraded goes in
/// and out only at every other one, 20 frames (1/3 s) apart, in the boot show as in idle; going in and coming out are each
/// one jerk path with the amber easing over it, every path jerks while Degraded, each path at a new angle, the shove is zero
/// at the shared keyframes, and the base design shoves 3 times a second; 72 of each 100 points and lines turn amber, 25%
/// brighter, the mark's too; the frames read the status door each frame. Fakes only: a walk of the stored idle ring, a
/// raster surface, the fake desktop host.
/// </summary>
public sealed class OrbDegradedTests
{
    private const double Frame = 1.0 / 60;
    private readonly FakeTimeProvider _clock = new(PacingClock.RunStart);

    [Fact]
    public void WithNothingDown_TheOrbStaysNormal()
    {
        var walk = IdleWalk.Over(OrbMotion.Stored.Graph);

        for (int frame = 0; frame < 200; frame++)
        {
            walk.Next(frame, anyDown: false).Should().Be(OrbDegradedLook.Normal);
        }
    }

    [Fact]
    public void ADown_GoesInAtTheNextSharedKeyframe_HoldsWhileDown_AndComesOutAtASharedKeyframe()
    {
        var walk = IdleWalk.Over(OrbMotion.Stored.Graph);
        var looks = new OrbDegradedLook[140];

        // Down from frame 25, between shared keyframes; Up again from frame 70.
        for (int frame = 0; frame < looks.Length; frame++)
        {
            looks[frame] = walk.Next(frame, anyDown: frame is >= 25 and < 70);
        }

        looks[..40].Should().AllSatisfy(look => look.Should().Be(OrbDegradedLook.Normal), "Degraded waits for the shared keyframe at 40");
        looks[40].Amber.Should().Be(0, "going in starts from the normal colour");
        looks[40].Jerking.Should().BeTrue("going in is a jerk path");
        looks[50].Amber.Should().BeApproximately(0.5, 1e-9, "the colour eases over the 20-frame path");
        looks[59].Amber.Should().BeInRange(0.9, 1);
        looks[60..80].Should().AllSatisfy(look => (look.Amber, look.Jerking).Should().Be((1.0, true)), "every path jerks while Degraded");
        looks[80].Amber.Should().Be(1, "coming out starts at the shared keyframe after Up");
        looks[80].Jerking.Should().BeTrue("coming out is a jerk path");
        looks[90].Amber.Should().BeApproximately(0.5, 1e-9);
        looks[100..].Should().AllSatisfy(look => look.Should().Be(OrbDegradedLook.Normal));
        new[] { looks[40].Path, looks[60].Path, looks[80].Path }.Should().OnlyHaveUniqueItems("each path is a new burst");
    }

    [Fact]
    public void ADownAtAnInBetweenKeyframe_WaitsForTheSharedOne()
    {
        var walk = IdleWalk.Over(OrbMotion.Stored.Graph);

        for (int frame = 0; frame < 40; frame++)
        {
            walk.Next(frame, anyDown: frame >= 30).Should().Be(OrbDegradedLook.Normal, "frame 30 is an in-between keyframe");
        }

        walk.Next(40, anyDown: true).Jerking.Should().BeTrue();
    }

    [Fact]
    public void TheBootShow_SharesItsKeyframes_SoTheMarkGoesDegradedWithTheShell()
    {
        BootShow show = BootShow.Create();
        OrbPose pose = show.Advance(0, anyDown: false);
        for (int frame = 1; frame <= 100; frame++)
        {
            pose = show.Advance(frame * Frame, anyDown: frame >= 70);
        }

        pose.Look.Morph.Should().Be(1, "the mark is showing");
        pose.Degraded.Jerking.Should().BeTrue("Degraded went in at the shared keyframe at frame 80, while the mark showed");
        int marked = AmberPixels(pose.Degraded, pose.Look);
        marked.Should().BeGreaterThan(AmberPixels(OrbDegradedLook.Normal, pose.Look), "the mark's points turn amber with the shell's");
    }

    [Theory]
    [InlineData(1, 2)]
    [InlineData(2, 4)]
    public void ShovesTwiceASecondWithReduceMotionOnAndFourTimesInTheFasterMode_EachHoldingThenSnappingBack(double pace, int perSecond)
    {
        // Tim: "Okay it should be 2 per second for reduced motion and 4 for faster."
        const int seconds = 4;
        double[] sizes = [.. Play(pace, downFrames: OrbOpening.FramesPerSecond * seconds, frames: OrbOpening.FramesPerSecond * (seconds + 1)).Select(look => look.Jerking ? Size(OrbJerk.Of(look, pace)!.Value) : 0)];
        int[] starts = [.. Enumerable.Range(1, sizes.Length - 1).Where(frame => sizes[frame] > 0 && sizes[frame - 1] <= 0)];

        for (int second = 0; second < seconds; second++)
        {
            starts.Count(frame => frame / OrbOpening.FramesPerSecond == second).Should().Be(perSecond, $"second {second} while Degraded is held");
        }

        foreach (int start in starts)
        {
            int end = start;
            while (sizes[end] > 0)
            {
                sizes[end].Should().BeApproximately(sizes[start], 0.2, "a shove holds at its full size");
                end++;
            }

            (end - start).Should().BeGreaterThan(1, "it holds for more than a frame");
            sizes[end].Should().Be(0, "then snaps straight back, with no slide");
        }

        Enumerable.Range(0, sizes.Length).Where(frame => frame % OrbDegraded.PathFrames == 0).Should()
            .AllSatisfy(frame => sizes[frame].Should().Be(0, "still at every shared keyframe"));
        sizes.Max().Should().BeLessThanOrEqualTo((0.35 * 3) + 1e-6, "the approved Light (0.35)");
    }

    [Fact]
    public void AJerkPath_ShovesSlicesAtItsOwnAngle()
    {
        OrbJerk middle = OrbJerk.Of(new OrbDegradedLook(1, 3, 0.2), 1)!.Value;
        OrbJerk other = OrbJerk.Of(new OrbDegradedLook(1, 4, 0.2), 1)!.Value;
        SKPoint[] shoved = [.. Grid().Select(point => middle.Shove(point.X, point.Y)).Where(shove => shove != SKPoint.Empty)];
        shoved.Should().NotBeEmpty("some slices are shoved");
        shoved.Length.Should().BeLessThan(Grid().Length, "not every slice is shoved");
        SKPoint[] otherShoved = [.. Grid().Select(point => other.Shove(point.X, point.Y)).Where(shove => shove != SKPoint.Empty)];
        Angle(otherShoved[0]).Should().NotBeApproximately(Angle(shoved[0]), 1e-3, "each burst has a new angle");
        OrbJerk.Of(OrbDegradedLook.Normal, 1).Should().BeNull("normal never jerks");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void ThePathsGoingInAndComingOutJerk_AndTheHeldPathsAtTheModesRate(double pace)
    {
        // Tim: "That's it it's all in all"; at 2 a second, one held 20-frame path in three falls between two shoves.
        OrbDegradedLook[] looks = [.. Play(pace, downFrames: OrbDegraded.PathFrames * 7, frames: OrbDegraded.PathFrames * 10)];
        int[] shoving = [.. Enumerable.Range(0, 10).Select(path => Enumerable.Range(path * OrbDegraded.PathFrames, OrbDegraded.PathFrames).Count(frame => looks[frame].Jerking && !OrbJerk.Of(looks[frame], pace)!.Value.Still))];

        shoving[0].Should().BePositive("the path going in jerks");
        shoving[7].Should().BePositive("the path coming out jerks");
        looks[7 * OrbDegraded.PathFrames].ComingOut.Should().BeTrue();
        shoving[1..7].Count(frames => frames > 0).Should().Be(pace > 1 ? 6 : 4, "with Reduce Motion on two held paths in three shove, in the faster mode every one");
        shoving[8..].Should().AllSatisfy(frames => frames.Should().Be(0, "normal again"));
    }

    [Fact]
    public void SeventyTwoOfEachHundred_TurnAmber_TwentyFivePercentBrighter_AndTheRestKeepTheirColour()
    {
        SKColor blue = new(76, 168, 232);

        Enumerable.Range(0, 100).Count(OrbAmber.Turns).Should().Be(72);
        int turns = Enumerable.Range(0, 100).First(OrbAmber.Turns);
        int keeps = Enumerable.Range(0, 100).First(index => !OrbAmber.Turns(index));
        OrbAmber.Of(turns, blue, 0.4, 0).Should().Be(blue.WithAlpha(102), "normal is the own colour");
        OrbAmber.Of(turns, blue, 0.4, 1).Should().Be(OrbAmber.Amber.WithAlpha(128), "full amber, 25% brighter");
        OrbAmber.Of(keeps, blue, 0.4, 1).Should().Be(blue.WithAlpha(102), "the rest keep their colour and light");
    }

    [Fact]
    public void TheWholeOrb_TurnsAmberWhenDegraded()
    {
        int normal = AmberPixels(OrbDegradedLook.Normal, OrbLook.Idle);
        int degraded = AmberPixels(new OrbDegradedLook(1, 5, 0.5), OrbLook.Idle);

        normal.Should().Be(0);
        degraded.Should().BeGreaterThan(1000, "the sphere, its filaments and its crust turn amber");
    }

    [Fact]
    public void TheFrames_ReadTheStatusDoorEachFrame_AndTheOrbGoesDegradedWhileAPartIsDown()
    {
        using var host = FakeDesktopHost.Begin(_clock);
        DesktopFrames frames = host.CreateFrames(RecordingPipeline.Create(), FrameStatistics.Create(), BootShow.Create());
        frames.Start(encoders: null);
        frames.Ready();
        _clock.Advance(TimeSpan.FromSeconds(8));
        frames.Render();
        frames.ShowFinished.Should().BeTrue();

        ServiceLookup.Get<IStatus>().Report(IStatus.WebEngineGraphics, PartState.Down, "gpu process 41 exited");
        Render(frames, 60);
        host.Window.Presented[^20..].Should().AllSatisfy(shown => shown.Degraded.Jerking.Should().BeTrue(), "within a second the orb is Degraded");

        ServiceLookup.Get<IStatus>().Report(IStatus.WebEngineGraphics, PartState.Up, "gpu process 42 started");
        Render(frames, 60);
        host.Window.Presented[^10..].Should().AllSatisfy(shown => shown.Degraded.Should().Be(OrbDegradedLook.Normal), "it comes back out once nothing is Down");
        host.Console.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Should().SatisfyRespectively(
            going => going.Should().MatchRegex("^orb state=degraded ms=[0-9]+$"),
            back => back.Should().MatchRegex("^orb state=normal ms=[0-9]+$"));
    }

    [Fact]
    public void TheOrbKeepsItsSpot_FromAPartGoingDownUntilItIsNormalAgain_ThoughThePageReportsPassingSlotsAsItLaysOutAgain()
    {
        // The take's recording: after the graphics restart the reloading page reported the orb's slot in the middle of a page
        // with no panel yet, and the orb left its spot just as Degraded went in.
        using var host = FakeDesktopHost.Begin(_clock);
        DesktopFrames frames = host.CreateFrames(RecordingPipeline.Create(), FrameStatistics.Create(), BootShow.Create());
        var spot = SKRect.Create(100, 200, 300, 300);
        var passing = SKRect.Create(362, 200, 300, 300);
        frames.OrbSlot = spot;
        frames.Start(encoders: null);
        frames.Ready();
        _clock.Advance(TimeSpan.FromSeconds(8));
        frames.Render();
        int before = host.Window.Presented.Count;

        ServiceLookup.Get<IStatus>().Report(IStatus.WebEngineGraphics, PartState.Down, "gpu process 41 exited");
        Render(frames, 3);
        frames.OrbSlot = passing;
        Render(frames, 60);
        ServiceLookup.Get<IStatus>().Report(IStatus.WebEngineGraphics, PartState.Up, "gpu process 42 started");
        frames.OrbSlot = spot;
        int back = RenderUntil(frames, host, "orb state=normal");

        host.Window.Presented.Skip(before).Take(63 + back).Should().AllSatisfy(shown => shown.OrbSlot.Should().Be(spot), "the orb stays in its spot through going in, held and coming out");
        host.Window.Presented.Skip(before).Should().Contain(shown => shown.Degraded.Jerking, "Degraded went in meanwhile");
        frames.OrbSlot = passing;
        Render(frames, 1);
        host.Window.Presented[^1].OrbSlot.Should().Be(passing, "once normal, the orb follows the page again");
    }

    [Fact]
    public void TheFrames_WriteTheOrbsDegradedLines_AtTheFramesWhereItGoesInAndHasComeBack()
    {
        using var host = FakeDesktopHost.Begin(_clock);
        DesktopFrames frames = host.CreateFrames(RecordingPipeline.Create(), FrameStatistics.Create(), BootShow.Create());
        frames.Start(encoders: null);
        frames.Ready();
        _clock.Advance(TimeSpan.FromSeconds(8));
        frames.Render();
        host.Console.Output.Should().BeEmpty("nothing is Down, so the orb is normal and nothing changed");

        ServiceLookup.Get<IStatus>().Report(IStatus.WebEngineGraphics, PartState.Down, "gpu process 41 exited");
        int goingIn = RenderUntil(frames, host, "orb state=degraded");
        host.Window.Presented[^1].Degraded.Jerking.Should().BeTrue("the line is written on the frame the orb starts going in");
        host.Window.Presented[^2].Degraded.Should().Be(OrbDegradedLook.Normal, "the frame before it was still normal");

        ServiceLookup.Get<IStatus>().Report(IStatus.WebEngineGraphics, PartState.Up, "gpu process 42 drawing the page for 1 s");
        int back = RenderUntil(frames, host, "orb state=normal");
        host.Window.Presented[^1].Degraded.Should().Be(OrbDegradedLook.Normal, "the line is written on the first frame back to normal");
        host.Window.Presented[^2].Degraded.Jerking.Should().BeTrue("the frame before it was the end of coming out");
        (goingIn + back).Should().BeLessThan(120, "each change waits at most for the next shared keyframes");
    }

    // The Degraded looks of a run of frames, Down for its first frames, from the shared keyframe at frame 0.
    private static IEnumerable<OrbDegradedLook> Play(double pace, int downFrames, int frames)
    {
        OrbDegraded degraded = OrbDegraded.Create();
        for (int frame = 0; frame < frames; frame++)
        {
            double seconds = (double)frame / OrbOpening.FramesPerSecond;
            var pose = new OrbPose(OrbLook.Idle, 0, 0, 0, (double)(frame % OrbGraph.KeyFrames) / OrbOpening.FramesPerSecond) { Key = frame / OrbGraph.KeyFrames, Faster = pace > 1 };
            yield return degraded.Next(pose, seconds, anyDown: frame < downFrames);
        }
    }

    // The largest shove any point of the orb takes in a frame of a jerk path.
    private static double Size(OrbJerk jerk) => Grid().Max(point => jerk.Shove(point.X, point.Y).Length);

    private static SKPoint[] Grid() => [.. Enumerable.Range(0, 3600).Select(at => new SKPoint(((at % 60) * 1f) - 30, ((at / 60) * 1f) - 30))];

    private static double Angle(SKPoint shove) => Math.Abs(Math.Atan2(shove.Y, shove.X) % Math.PI);

    // The pixels of a drawn idle orb that are amber: red well above blue.
    private static int AmberPixels(OrbDegradedLook degraded, OrbLook look)
    {
        using OrbScene scene = OrbScene.Create((width, height) => SKSurface.Create(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul)));
        using SKSurface surface = SKSurface.Create(new SKImageInfo(300, 300, SKColorType.Bgra8888, SKAlphaType.Premul));
        surface.Canvas.Clear(SKColors.Black);
        scene.Draw(surface.Canvas, 1, SKRect.Create(10, 10, 280, 280), OrbPose.AtRest(look) with { Degraded = degraded });
        using SKPixmap pixels = surface.PeekPixels();
        int amber = 0;
        for (int y = 0; y < 300; y++)
        {
            for (int x = 0; x < 300; x++)
            {
                SKColor colour = pixels.GetPixelColor(x, y);
                if (colour.Red > colour.Blue + 20)
                {
                    amber++;
                }
            }
        }

        return amber;
    }

    // Renders frame by frame until the run output gains the line; gives how many frames that took.
    private int RenderUntil(DesktopFrames frames, FakeDesktopHost host, string line)
    {
        for (int frame = 1; frame <= 120; frame++)
        {
            _clock.Advance(TimeSpan.FromSeconds(Frame));
            frames.Render();
            if (host.Console.Output.Contains(line, StringComparison.Ordinal))
            {
                return frame;
            }
        }

        throw new Xunit.Sdk.XunitException($"No \"{line}\" within 120 frames.");
    }

    private void Render(DesktopFrames frames, int count)
    {
        for (int frame = 0; frame < count; frame++)
        {
            _clock.Advance(TimeSpan.FromSeconds(Frame));
            frames.Render();
        }
    }

    /// <summary>A walk of the stored idle ring, one 10-frame route per keyframe, frame by frame from its first keyframe.</summary>
    private sealed class IdleWalk
    {
        private readonly OrbGraph _graph;
        private readonly OrbDegraded _degraded = OrbDegraded.Create();
        private readonly int _firstKey;

        private IdleWalk(OrbGraph graph)
        {
            _graph = graph;
            _firstKey = graph.Edges[graph.FindEdge(OrbClip.Idle)].From;
        }

        internal static IdleWalk Over(OrbGraph graph) => new(graph);

        internal OrbDegradedLook Next(int frame, bool anyDown)
        {
            int edge = _graph.FindEdge(OrbClip.Idle, _firstKey + ((frame / 10) % 10));
            var pose = new OrbPose(OrbLook.Idle, edge, 0, 0, (frame % 10) * Frame) { Key = frame / 10 };
            return _degraded.Next(pose, frame * Frame, anyDown);
        }
    }
}
