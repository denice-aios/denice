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
/// The Degraded orb (ring.html; decided 2026-12-06 and 2026-12-07; Tim: "Start right away... let's see if that does it"):
/// Degraded goes in on the frame a part goes Down and comes out on the frame none is, with no keyframe wait and no least
/// hold; the amber eases in and out over one step (20 frames, 1/3 s), its first frame the one it changes on; the orb is
/// torn from going in until it has come all the way out, by shoves twice a second with Reduce Motion on and four times in
/// the faster mode, each holding its whole slot, counted from the moment it went in; 72 of each 100 points and lines turn
/// amber, 25% brighter, the mark's too; the frames read the status door each frame. Fakes only: the Degraded play, a
/// raster surface, the fake desktop host.
/// </summary>
public sealed class OrbDegradedTests
{
    private const double Frame = 1.0 / 60;
    private readonly FakeTimeProvider _clock = new(PacingClock.RunStart);

    [Fact]
    public void WithNothingDown_TheOrbStaysNormal()
    {
        Walk(frames: 200, down: _ => false).Should().AllSatisfy(look => look.Should().Be(OrbDegradedLook.Normal));
    }

    [Fact]
    public void ADown_GoesInOnItsOwnFrame_FullAmberByAThirdOfASecond_HeldWhileDown_AndComesOutOnTheFrameNoneIs()
    {
        // Down from frame 25, between keyframes; Up again from frame 70.
        OrbDegradedLook[] looks = Walk(frames: 140, down: frame => frame is >= 25 and < 70);
        const int full = 25 + OrbDegraded.EaseFrames - 1;
        const int whole = 70 + OrbDegraded.EaseFrames - 1;

        looks[..25].Should().AllSatisfy(look => look.Should().Be(OrbDegradedLook.Normal), "nothing was Down yet");
        looks[25].Jerking.Should().BeTrue("Degraded goes in on the frame the part goes Down");
        looks[25].Amber.Should().BePositive("the amber starts rising on that very frame");
        looks[25..full].Select(look => look.Amber).Should().BeInAscendingOrder().And.OnlyHaveUniqueItems("it eases in, rising each frame");
        ((full - 25) / (double)OrbOpening.FramesPerSecond).Should().BeLessThanOrEqualTo(OrbDegraded.EaseSeconds);
        looks[full..70].Should().AllSatisfy(look => (look.Amber, look.Jerking).Should().Be((1.0, true)), "full amber by a third of a second, held while Down");
        looks[70].Amber.Should().BeLessThan(1, "coming out starts on the frame nothing is Down");
        looks[70..whole].Select(look => look.Amber).Should().BeInDescendingOrder().And.OnlyHaveUniqueItems("it eases out, falling each frame");
        looks[70..whole].Should().AllSatisfy(look => look.Jerking.Should().BeTrue("torn until it has come all the way out"));
        looks[whole..].Should().AllSatisfy(look => look.Should().Be(OrbDegradedLook.Normal), "out a third of a second after the Up");
        looks[25..whole].Select(look => look.Episode).Distinct().Should().ContainSingle("one time in");
    }

    [Fact]
    public void ADownWhileComingOut_TurnsBackFromWhereTheAmberStood_AsTheSameTimeIn()
    {
        OrbDegradedLook[] looks = Walk(frames: 120, down: frame => frame is < 40 or >= 48);

        looks[47].Amber.Should().BeInRange(0.01, 0.99, "partly out");
        looks[48].Amber.Should().BeGreaterThan(looks[47].Amber, "it turns back on the frame the part goes Down again, with no jump");
        (looks[48].Amber - looks[47].Amber).Should().BeLessThan(0.2);
        looks[48].Episode.Should().Be(looks[47].Episode, "it never came out, so the shoves keep counting");
        looks[48].Seconds.Should().BeApproximately(48 * Frame, 1e-9);
        looks[^1].Amber.Should().Be(1);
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
        pose.Degraded.Jerking.Should().BeTrue("Degraded went in at frame 70, while the mark showed");
        int marked = AmberPixels(pose.Degraded, pose.Look);
        marked.Should().BeGreaterThan(AmberPixels(OrbDegradedLook.Normal, pose.Look), "the mark's points turn amber with the shell's");
    }

    [Theory]
    [InlineData(1, 2, 0)]
    [InlineData(2, 4, 0)]
    [InlineData(1, 2, 7)]
    [InlineData(2, 4, 13)]
    public void ShovesTwiceASecondWithReduceMotionOnAndFourTimesInTheFasterMode_EachLastingItsWholeSlot_BackToBack_FromGoingIn(double pace, int perSecond, int downAt)
    {
        // Tim: "there can be 4 shoves a second (2 in reduced) but they must last .25 seconds or .5 seconds respectrively."
        const int seconds = 4;
        int upAt = downAt + (OrbOpening.FramesPerSecond * seconds);
        OrbJerk?[] jerks = [.. Walk(upAt + OrbOpening.FramesPerSecond, frame => frame >= downAt && frame < upAt).Select(look => OrbJerk.Of(look, pace))];
        int degraded = Array.FindLastIndex(jerks, jerk => jerk is not null) + 1;
        int slot = OrbOpening.FramesPerSecond / perSecond;

        jerks.Take(downAt).Should().NotContain(jerk => jerk != null, "whole before the part goes Down");
        jerks[downAt..degraded].Should().AllSatisfy(jerk => jerk.Should().NotBeNull("from going in to coming out the orb is always torn"));
        jerks[degraded..].Should().AllSatisfy(jerk => jerk.Should().BeNull("whole again once it has come out"));
        degraded.Should().Be(upAt + OrbDegraded.EaseFrames - 1, "it comes out over one step from the Up, with no keyframe wait");
        for (int frame = downAt; frame < degraded; frame++)
        {
            jerks[frame]!.Value.Slot.Should().Be((frame - downAt) / slot, $"frame {frame}: each shove holds its whole {slot}-frame slot from going in, and the next replaces it at once");
        }

        for (int second = 0; second < seconds; second++)
        {
            Enumerable.Range(downAt + (second * OrbOpening.FramesPerSecond), OrbOpening.FramesPerSecond).Select(frame => jerks[frame]!.Value.Slot).Distinct().Should().HaveCount(perSecond, $"{perSecond} shoves in second {second}");
        }

        double[] sizes = [.. jerks[downAt..degraded].Select(jerk => Size(jerk!.Value))];
        sizes.Should().AllSatisfy(size => size.Should().BePositive().And.BeLessThanOrEqualTo((0.35 * 3) + 1e-6, "the approved Light (0.35)"));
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

    [Theory]
    [InlineData(IStatus.WebEngineGraphics)]
    [InlineData(IStatus.WebEngineAudio)]
    [InlineData(IStatus.DeniceAudio)]
    public void TheFrames_ReadTheStatusDoorEachFrame_AndTheOrbGoesDegradedWhileAPartIsDown(string part)
    {
        using var host = FakeDesktopHost.Begin(_clock);
        DesktopFrames frames = host.CreateFrames(RecordingPipeline.Create(), FrameStatistics.Create(), BootShow.Create());
        frames.Start(encoders: null);
        _ = frames.PlanFinish(frames.Seconds, static () => true);
        _clock.Advance(TimeSpan.FromSeconds(8));
        frames.Render();
        frames.ShowFinished.Should().BeTrue();

        ServiceLookup.Get<IStatus>().Report(part, PartState.Down, "it failed");
        Render(frames, 60);
        host.Window.Presented[^20..].Should().AllSatisfy(shown => shown.Degraded.Jerking.Should().BeTrue(), "within a second the orb is Degraded");

        ServiceLookup.Get<IStatus>().Report(part, PartState.Up, "it recovered");
        Render(frames, 60);
        host.Window.Presented[^10..].Should().AllSatisfy(shown => shown.Degraded.Should().Be(OrbDegradedLook.Normal), "it comes back out once nothing is Down");
        OrbLines(host).Should().SatisfyRespectively(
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
        _ = frames.PlanFinish(frames.Seconds, static () => true);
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
        _ = frames.PlanFinish(frames.Seconds, static () => true);
        _clock.Advance(TimeSpan.FromSeconds(8));
        frames.Render();
        OrbLines(host).Should().BeEmpty("nothing is Down, so the orb is normal and nothing changed");

        int beforeDown = host.Window.Presented.Count;
        ServiceLookup.Get<IStatus>().Report(IStatus.WebEngineGraphics, PartState.Down, "gpu process 41 exited");
        RenderUntil(frames, host, "orb state=degraded");
        int goingIn = host.Window.Presented.Count - beforeDown;
        host.Window.Presented[^1].Degraded.Jerking.Should().BeTrue("the line is written on the frame the orb starts going in");
        host.Window.Presented[^2].Degraded.Should().Be(OrbDegradedLook.Normal, "the frame before it was still normal");

        int beforeUp = host.Window.Presented.Count;
        ServiceLookup.Get<IStatus>().Report(IStatus.WebEngineGraphics, PartState.Up, "gpu process 42 drawing the page for 1 s");
        RenderUntil(frames, host, "orb state=normal");
        int back = host.Window.Presented.Count - beforeUp;
        host.Window.Presented[^1].Degraded.Should().Be(OrbDegradedLook.Normal, "the line is written on the first frame back to normal");
        host.Window.Presented[^2].Degraded.Jerking.Should().BeTrue("the frame before it was the end of coming out");
        goingIn.Should().Be(1, "it goes in on the first frame drawn after the part went Down");
        back.Should().Be(OrbDegraded.EaseFrames, "it comes out over one step from the first frame drawn after the Up, and the next is normal");
    }

    // The Degraded looks of a run of frames, from frame 0, Down in the frames given.
    private static OrbDegradedLook[] Walk(int frames, Func<int, bool> down)
    {
        OrbDegraded degraded = OrbDegraded.Create();
        return [.. Enumerable.Range(0, frames).Select(frame => degraded.Next(frame * Frame, down(frame)))];
    }

    // The largest shove any point of the orb takes in a frame of a jerk path.
    // The orb's Degraded lines in the run output: its state lines, the display stack's showing lines left out.
    private static string[] OrbLines(FakeDesktopHost host) =>
        [.. host.Console.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(line => line.StartsWith("orb state=", StringComparison.Ordinal))];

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
}
