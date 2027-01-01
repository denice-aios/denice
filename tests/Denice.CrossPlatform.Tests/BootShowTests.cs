// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Desktop.Audio;
using Denice.Desktop.Frames;
using Denice.Desktop.Recording;
using Denice.Engine;
using FluentAssertions;
using Microsoft.Extensions.Time.Testing;
using SkiaSharp;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The boot show on every OS: the approved beats snapped to the shared keyframes and their minimum holds, played as the
/// stored clips (the lead-in's chain, mark loops of one to three 10-frame steps, the jitter's chain), readiness driving the
/// jitter and its sound at the next return to the mark that is a shared keyframe, the show's end, the base design by
/// default and the faster mode only while Reduce Motion is off, and the orb drawn in the show's look from the window's first
/// frame. The show plans its sound at
/// ready; the run's frames hand it to the mixer on each test's fake host, which plays it at its planned moment whether or
/// not a frame is drawn (its end on the start's timeline is the desktop run's, in <see cref="DesktopRunTests"/>).
/// </summary>
public sealed class BootShowTests
{
    private const double Frame = 1.0 / 60;
    private const int ShortLeadFrames = MixerCore.SampleRate * 8 / 100;
    private const double Step = 10.0 / 60;
    private const double Stored = 1e-6;
    private static readonly double Lead = HostSound.Inviting.LeadSeconds;

    // The warm-up: the static (the sound's lead) and the coin's turns and stillness, all ending at the thump.
    private static readonly double WarmUp = Math.Max(Lead, BootShow.CoinTurnSeconds + BootShow.CoinStillSeconds);
    private readonly FakeTimeProvider _clock = new(PacingClock.RunStart);

    [Fact]
    public void AFastStartHoldsTheMarkUntilTheWarmUpFitsAfterReadyAndTheFormedCoin()
    {
        BootShow show = Show();
        Play(show, 0, 0.3);

        show.Ready(0.3, static () => true);

        double earliest = Math.Max(BootShow.JitterFrom, BootShow.MarkFormed + WarmUp);
        show.JitterAt.Should().BeGreaterThanOrEqualTo(earliest - 1e-9, "the warm-up starts once Denice is ready and the coin has formed");
        show.JitterAt.Should().BeLessThan(earliest + (4 * Step) + 1e-9, "the jitter starts at a return to the mark within a loop and a step");
        ShouldBeShared(show.JitterAt);
        show.Sound.Should().BeSameAs(HostSound.Inviting);
        show.SoundAt.Should().BeApproximately(show.JitterAt - Lead, 1e-9, "the sound starts its lead before the jitter");
        show.SoundAt.Should().BeGreaterThanOrEqualTo(BootShow.MarkFormed, "the static starts once ready and formed, never before");
        Play(show, 0.3, show.JitterAt - Frame);
        OrbLook held = show.Advance(show.JitterAt - Frame).Look;
        held.Morph.Should().Be(1, "the mark holds until the jitter");
        held.Jitter.Should().Be(0);
        show.Advance(show.JitterAt).Look.Jitter.Should().Be(1, "the jitter starts at its planned return to the mark");
        show.Advance(show.JitterAt + (BootShow.End - BootShow.JitterFrom) - Frame);
        show.Finished.Should().BeFalse();
        show.Advance(show.JitterAt + (BootShow.End - BootShow.JitterFrom));
        show.Finished.Should().BeTrue();
    }

    [Fact]
    public void AFastStartWithAShortSoundStillGivesTheCoinItsTurnsAndItsStillnessBeforeTheThump()
    {
        HostSound sound = HostSound.Read(BootSoundTests.Wav(new short[ShortLeadFrames * 2], cue: ShortLeadFrames));
        BootShow show = BootShow.Create(sound);
        Play(show, 0, 0.3);

        show.Ready(0.3, static () => true);

        show.JitterAt.Should().BeApproximately(220.0 / 60, 1e-9, "the formed coin at frame 80, then 2.25 s of turns and stillness, to the next shared return to the mark");
        show.Sound.Should().BeSameAs(sound);
        show.SoundAt.Should().BeApproximately(show.JitterAt - sound.LeadSeconds, 1e-9, "the sound starts its lead before the jitter");
        Play(show, 0.3, show.JitterAt - Frame);
        show.Advance(show.JitterAt).Look.Jitter.Should().Be(1, "the jitter starts at its planned return to the mark");
        show.Advance(show.JitterAt + (BootShow.End - BootShow.JitterFrom) - Frame);
        show.Finished.Should().BeFalse();
        show.Advance(show.JitterAt + (BootShow.End - BootShow.JitterFrom));
        show.Finished.Should().BeTrue();
    }

    [Theory]
    [InlineData(0.3)]
    [InlineData(1.0)]
    [InlineData(4.2)]
    [InlineData(8)]
    public void TheWarmUp_StaticThenOneTurnOverTwoSecondsThenAQuarterSecondStill_EndsAtTheThump(double ready)
    {
        // Tim: "warm up, .25 turn starts / turn for 2.0 / .25 after turn ends stable. / Durring that time static. / End
        // thump." and "Static start's when it has to... maybe when the turn starts.  Do the math the end of the static and
        // the thump and the still time shoudl align corectly." and "the logo should only do two flips.  4 is too much."
        BootShow show = Show();
        Play(show, 0, ready);
        show.CoinTurnsAt(ready).Should().Be(0, "the coin is still before ready");

        show.Ready(ready, static () => true);

        double thump = show.JitterAt;
        double turnsFrom = thump - BootShow.CoinStillSeconds - BootShow.CoinTurnSeconds;
        show.SoundAt.Should().BeApproximately(thump - Lead, 1e-9, "the static ends at the thump");
        show.SoundAt.Should().BeGreaterThanOrEqualTo(Math.Max(ready, BootShow.MarkFormed) - 1e-9, "the warm-up starts once Denice is ready and the coin has formed");
        show.SoundAt.Should().BeLessThanOrEqualTo(turnsFrom, "the static starts as the turns do, a moment before");
        show.CoinTurnsAt(turnsFrom - Frame).Should().Be(0, "still before the turns");
        show.CoinTurnsAt(turnsFrom + 1).Should().BeApproximately(0.5, 1e-9, "the flip to its back, a second in");
        show.CoinTurnsAt(thump - BootShow.CoinStillSeconds).Should().Be(1, "exactly one full turn, two flips, over 2.0 s, back at its start angle");
        show.CoinTurnsAt(thump - BootShow.CoinStillSeconds - Frame).Should().BeLessThan(BootShow.CoinTurns);
        show.CoinTurnsAt(thump).Should().Be(BootShow.CoinTurns, "still for 0.25 s before the thump");
        show.Advance(thump - Frame).Look.Jitter.Should().Be(0);
        show.Advance(thump).Look.Jitter.Should().Be(1, "the thump: all the startup steps are done");
        show.Advance(thump).CoinTurns.Should().Be(BootShow.CoinTurns);
    }

    [Fact]
    public void ASlowStartHoldsTheMarkAsALiveCoreModeUntilReady()
    {
        BootShow show = Show();
        OrbPose pose = show.Advance(7.9);
        OrbLook held = pose.Look;

        held.Morph.Should().Be(1, "the mark is formed");
        held.Jitter.Should().Be(0);
        held.Radius.Should().Be(0.75);
        pose.Edge.Should().BeGreaterThanOrEqualTo(0, "the hold plays a stored mark loop: the orb keeps moving around it");
        show.Sound.Should().BeNull("ready has not reached the show");
        show.SoundAt.Should().Be(double.PositiveInfinity);

        show.Ready(8, static () => true);
        show.JitterAt.Should().BeGreaterThanOrEqualTo(8 + WarmUp, "the sound's surge leads the jitter as on the page");
        show.JitterAt.Should().BeLessThan(8 + WarmUp + (4 * Step) + 1e-9, "the jitter starts at a return to the mark within a loop and a step");
        ShouldBeShared(show.JitterAt);
        show.SoundAt.Should().BeApproximately(show.JitterAt - Lead, 1e-9, "the sound starts its lead before the jitter");
        show.SoundAt.Should().BeGreaterThanOrEqualTo(8, "the sound is planned at ready, never before it");
        show.Advance(8).Look.Jitter.Should().Be(0, "the mark holds through the sound's lead");
        show.Advance(show.JitterAt - Frame).Look.Jitter.Should().Be(0);
        show.Advance(show.JitterAt).Look.Jitter.Should().Be(1);
        show.Advance(show.JitterAt + (BootShow.End - BootShow.JitterFrom) - Frame);
        show.Finished.Should().BeFalse("the show ends only after the jitter, the opening and idle have played");
        show.Advance(show.JitterAt + (BootShow.End - BootShow.JitterFrom));
        show.Finished.Should().BeTrue();
    }

    [Fact]
    public void WithoutReadyTheJitterNeverStartsAndTheShowNeverEnds()
    {
        BootShow show = Show();

        for (double seconds = 0; seconds < 30; seconds += 0.25)
        {
            OrbLook look = show.Advance(seconds).Look;
            look.Jitter.Should().Be(0);
        }

        show.Finished.Should().BeFalse();
        show.Sound.Should().BeNull();
    }

    [Fact]
    public void OnlyTheFirstReadyCountsAndTheShowEndsOnce()
    {
        BootShow show = Show();
        show.Ready(3, static () => true);
        double soundAt = show.SoundAt;
        show.Ready(5, static () => true);
        show.JitterAt.Should().BeInRange(3 + WarmUp, 3 + WarmUp + (4 * Step) + 1e-9);
        show.SoundAt.Should().Be(soundAt);

        Play(show, 0, show.JitterAt + (BootShow.End - BootShow.JitterFrom));

        show.Finished.Should().BeTrue();
    }

    [Fact]
    public void AWithdrawnPlan_IsNeverAskedAgain_AndTheNextReadyPlansFromItsOwnMoment_UntilTheJitterStarts()
    {
        // A start's first attempt lost its warm-up after its plan reached the show: the mark loops on its unanswered release,
        // the plan is withdrawn, and the second attempt's plan is the one that can end the show.
        BootShow show = Show();
        int firstAsked = 0;
        show.Ready(3, () => ++firstAsked < 0);
        double firstJitter = show.JitterAt;
        Play(show, 0, firstJitter + 2);
        firstAsked.Should().BePositive("the first plan's release was asked at its jitter and answered no");
        int askedBeforeWithdrawal = firstAsked;

        show.Withdraw().Should().BeTrue();
        show.IsReady.Should().BeFalse();
        show.Sound.Should().BeNull();
        show.Ready(firstJitter + 2, static () => true);
        show.JitterAt.Should().BeGreaterThanOrEqualTo(firstJitter + 2 + WarmUp, "the second plan leaves its own warm-up its time from its own moment");
        show.Ready(firstJitter + 9, static () => true);
        double secondJitter = show.JitterAt;
        secondJitter.Should().BeLessThan(firstJitter + 9 + WarmUp, "within an attempt only the first ready counts");
        double end = secondJitter + (BootShow.End - BootShow.JitterFrom);
        Play(show, firstJitter + 2, end - Frame);
        _ = show.Advance(end - Frame);

        firstAsked.Should().Be(askedBeforeWithdrawal, "a withdrawn release is never asked again");
        show.Withdraw().Should().BeFalse("the second plan's jitter started at its own time, and once it has nothing is withdrawn");
        show.Finished.Should().BeFalse("the jitter's last beat ends at the show's end, not a frame before");
        _ = show.Advance(end);
        show.Finished.Should().BeTrue("the second plan's jitter runs to the show's end");
    }

    [Fact]
    public void TheBeatsAreTheApprovedAnimationsLooksSnappedToTheSharedKeyframes()
    {
        new[] { BootShow.MarkFrom, BootShow.MarkFormed, BootShow.JitterFrom, BootShow.OpenFrom, BootShow.IdleFrom, BootShow.End }
            .Select(beat => beat * 60).Should().Equal([40, 80, 120, 140, 240, 280], (a, b) => Math.Abs(a - b) < 1e-9, "every beat is on a 20-frame step");
        BootShow.LookAt(0).Fade.Should().Be(0, "the tight orb fades in over its first 0.25 s");
        BootShow.LookAt(0.3).Should().Be(OrbLook.Tight);
        BootShow.LookAt(BootShow.MarkFormed).Should().Be(OrbLook.Tight with { Radius = 0.75, Morph = 1, Filaments = 0.1 }, "the core has become the mark by frame 80");
        BootShow.LookAt(BootShow.JitterFrom).Should().Be(OrbLook.Tight with { Radius = 0.75, Morph = 1, Filaments = 0.25, Jitter = 1 });
        BootShow.LookAt(BootShow.OpenFrom).Morph.Should().Be(0, "the mark has left by frame 140");
        BootShow.LookAt(BootShow.IdleFrom).Should().Be(OrbLook.Idle, "the orb is at idle from frame 240");
        BootShow.LookAt(BootShow.End).Should().Be(OrbLook.Idle);
        BootShow.HoldLook.Should().Be(BootShow.LookAt(BootShow.MarkFormed));
    }

    [Theory]
    [InlineData(0.3)]
    [InlineData(2.05)]
    [InlineData(2.4)]
    [InlineData(5.55)]
    public void TheJitterStartsOnASharedKeyframe(double ready)
    {
        BootShow show = Show();
        Play(show, 0, ready);

        show.Ready(ready, static () => true);

        ShouldBeShared(show.JitterAt);
        show.JitterAt.Should().BeGreaterThanOrEqualTo(Math.Max(BootShow.JitterFrom, Math.Max(ready, BootShow.MarkFormed) + WarmUp) - 1e-9);
    }

    [Fact]
    public void TheBaseDesignIsTheDefaultAndTheFasterModePlaysOnlyWhileReduceMotionIsOff()
    {
        BootShow show = Show();

        show.Advance(1).Faster.Should().BeFalse("the default is the base design");
        show.Advance(1).Pace.Should().Be(1);
        show.FollowMotion(false);
        show.Advance(1.1).Faster.Should().BeTrue("Reduce Motion is off");
        show.FollowMotion(true);
        show.Advance(1.2).Faster.Should().BeFalse();
        show.Ready(1.2, static () => true);
        Play(show, 1.2, show.JitterAt + (BootShow.End - BootShow.JitterFrom));
        show.Finished.Should().BeTrue("the show plays the same in both");
    }

    [Fact]
    public void ItNeedsItsSoundAndItsMotion()
    {
        Action noSound = () => BootShow.Create(null!);
        Action noMotion = () => BootShow.Create(null!, HostSound.Inviting);

        noSound.Should().Throw<ArgumentNullException>();
        noMotion.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void TheFramesDrawTheShowFromTheFirstFrameAndReadyStartsItsJitterAndSound()
    {
        using var host = FakeDesktopHost.Begin(_clock);
        FrameStatistics statistics = FrameStatistics.Create();
        DesktopFrames frames = host.CreateFrames(RecordingPipeline.Create(), statistics, BootShow.Create());
        frames.Start(encoders: null);

        FakeDesktopWindow.Presentation first = host.Window.Presented.Single();
        first.OrbSlot.Should().Be(SKRect.Create(374, 246, 276, 276), "the orb is drawn from the first frame in the None slot");
        ShouldMatch(first.Look, BootShow.LookAt(0));

        _clock.Advance(TimeSpan.FromSeconds(3));
        frames.Render();
        host.Window.Presented[^1].Look.Morph.Should().Be(1, "the mark holds until ready");
        statistics.ShowReadySeconds.Should().BeNull("ready has not reached the show");
        _ = frames.PlanFinish(frames.Seconds, static () => true);
        frames.ShowFinished.Should().BeFalse();
        BootShow planned = BootShow.Create();
        planned.Advance(0);
        planned.Advance(3);
        planned.Ready(3, static () => true);
        statistics.ShowReadySeconds.Should().Be(3, "the statistics keep when ready reached the show on the frame clock");
        statistics.ShowJitterSeconds.Should().BeApproximately(planned.JitterAt, 1e-9, "and the jitter the show's rule puts after it");
        _clock.Advance(TimeSpan.FromSeconds(Frame));
        frames.PlanFinish(frames.Seconds, static () => true).Should().BeNull("only the first plan counts");
        statistics.ShowReadySeconds.Should().Be(3, "only the first ready counts");
        int framesToJitter = (int)Math.Ceiling((planned.JitterAt - 3) / Frame) + 1;
        for (int frame = 0; frame < framesToJitter && !(host.Window.Presented[^1].Look.Jitter > 0); frame++)
        {
            _clock.Advance(TimeSpan.FromSeconds(Frame));
            frames.Render();
        }

        host.Window.Presented[^1].Look.Jitter.Should().BePositive("the jitter follows ready at the next return to the mark once the start went online");
        host.Sounds.Should().BeEmpty("the frames play nothing: the page plays the lead, and the hit follows only the start's commit");

        _clock.Advance(TimeSpan.FromSeconds(BootShow.End - BootShow.JitterFrom));
        frames.Render();
        frames.ShowFinished.Should().BeTrue();
        host.Window.Presented[^1].Look.Should().Be(OrbLook.Idle);
    }

    [Fact]
    public void TheFinishPlanGivesTheLeadsAndTheJittersMomentsOnTheFrameClockAndTheHostClock_AndPlaysNothing()
    {
        using var host = FakeDesktopHost.Begin(_clock);
        DesktopFrames frames = host.CreateFrames(RecordingPipeline.Create(), FrameStatistics.Create(), BootShow.Create());
        long origin = FrameClock.Nanoseconds(_clock.GetTimestamp());
        frames.Start(encoders: null);
        _clock.Advance(TimeSpan.FromSeconds(3));
        FinishPlan plan = frames.PlanFinish(frames.Seconds, static () => true)!.Value;
        BootShow planned = BootShow.Create();
        planned.Ready(3, static () => true);

        plan.LeadAt.Should().BeApproximately(planned.SoundAt, 1e-9, "the lead is due its lead before the jitter");
        plan.JitterAt.Should().BeApproximately(planned.JitterAt, 1e-9);
        plan.LeadAtNanoseconds.Should().BeCloseTo(origin + (long)Math.Round(planned.SoundAt * 1e9), 1_000_000_000 / MixerCore.SampleRate, "on the host clock the mixer follows");
        plan.JitterAtNanoseconds.Should().BeCloseTo(origin + (long)Math.Round(planned.JitterAt * 1e9), 1_000_000_000 / MixerCore.SampleRate);
        host.Sounds.Should().BeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AJitterDueWhileTheStartsAnswerIsPending_HoldsTheMarksFinishedPose_ThenStartsWholeOnTheFirstFrameReleased(bool reducedMotion)
    {
        // The start's answer is still pending at the jitter's mark (Denice Audio's hit cycle not yet decided): the walk holds
        // the mark's whole pose, the coin's turn finished, for every frame while it waits, asking again for each; once the start
        // went online the jitter starts from that frame, with no loop before it, and runs its whole length to the show's end.
        BootShow show = Show();
        show.FollowMotion(reducedMotion);
        bool? answer = null;
        int asked = 0;
        show.Ready(0.3, () =>
        {
            asked++;
            return answer;
        });
        double jitterAt = show.JitterAt;
        Play(show, 0, jitterAt - Frame);
        asked.Should().Be(0, "the mark asks only once the jitter is due");

        OrbPose held = show.Advance(jitterAt);
        asked.Should().Be(1);
        held.CoinTurns.Should().Be(BootShow.CoinTurns, "the coin's turn is finished at the mark");
        held.Look.Morph.Should().Be(1, "the mark is formed");
        held.Look.Jitter.Should().Be(0, "nothing of the jitter shows while the answer is pending");
        held.Seconds.Should().Be(0, "the mark's own pose, at the start of its step");
        held.Faster.Should().Be(!reducedMotion);
        double seconds = jitterAt + Frame;
        for (; seconds < jitterAt + 0.19; seconds += Frame)
        {
            show.Advance(seconds).Should().Be(held, "every frame while the answer is pending holds the mark's whole pose");
        }

        asked.Should().BeGreaterThan(10, "the answer is asked again for each frame while it is pending");
        answer = true;
        OrbPose first = show.Advance(seconds);
        first.Look.Jitter.Should().Be(1, "the jitter starts on the first frame after the start went online");
        first.Seconds.Should().Be(0, "from its first moment, so none of it is shortened");
        first.ClipSeconds.Should().Be(0);
        double end = seconds + (BootShow.End - BootShow.JitterFrom);
        Play(show, seconds + Frame, end - Frame);
        _ = show.Advance(end - Frame);
        show.Finished.Should().BeFalse("the jitter's last beat ends at the show's end, not a frame before");
        _ = show.Advance(end);
        show.Finished.Should().BeTrue("the whole jitter played");
        show.Withdraw().Should().BeFalse("once the jitter has started nothing is withdrawn");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AHeldMark_WhoseStartIsRefusedOrWithdrawn_LoopsOnItsKeyframes_AndNeverShowsTheJitter(bool withdrawn)
    {
        // Denice Audio's cutoff passed or the output skipped the hit's cycle: the pending answer becomes no, and the mark loops on
        // from where the hold began, on its own keyframes. A withdrawn plan ends the hold the same way, and the next plan's jitter
        // lands on its own shared keyframe.
        BootShow show = Show();
        bool? answer = null;
        show.Ready(0.3, () => answer);
        double jitterAt = show.JitterAt;
        Play(show, 0, jitterAt + 0.1);
        OrbPose held = show.Advance(jitterAt + 0.1);
        held.Look.Jitter.Should().Be(0);
        if (withdrawn)
        {
            show.Withdraw().Should().BeTrue("the jitter never started");
        }
        else
        {
            answer = false;
        }

        OrbPose looped = show.Advance(jitterAt + 0.2);
        looped.Should().NotBe(held, "the mark loops on");
        looped.Seconds.Should().BeApproximately(0.2 - Step, 1e-9, "the loop goes on from where the hold began, on its keyframes");
        for (double seconds = jitterAt + 0.2; seconds < jitterAt + 3; seconds += Frame)
        {
            show.Advance(seconds).Look.Jitter.Should().Be(0, "no thump is shown for a start that did not commit");
        }

        show.Finished.Should().BeFalse();
        if (withdrawn)
        {
            show.Ready(jitterAt + 3, static () => true);
            ShouldBeShared(show.JitterAt);
            Play(show, jitterAt + 3, show.JitterAt - Frame);
            show.Advance(show.JitterAt).Look.Jitter.Should().Be(1, "the next plan's jitter starts at its own planned return to the mark");
        }
    }

    [Fact]
    public void AStartThatDidNotGoOnline_NeverShowsTheJitter_TheMarkKeepsLooping()
    {
        using var host = FakeDesktopHost.Begin(_clock);
        DesktopFrames frames = host.CreateFrames(RecordingPipeline.Create(), FrameStatistics.Create(), BootShow.Create());
        frames.Start(encoders: null);
        _clock.Advance(TimeSpan.FromSeconds(3));
        FinishPlan plan = frames.PlanFinish(frames.Seconds, static () => false)!.Value;

        for (double seconds = 3; seconds < plan.JitterAt + 6; seconds += Frame)
        {
            _clock.Advance(TimeSpan.FromSeconds(Frame));
            frames.Render();
            host.Window.Presented[^1].Look.Jitter.Should().Be(0, "no thump is shown for a start that did not commit");
        }

        frames.ShowFinished.Should().BeFalse();
    }

    [Theory]
    [InlineData(0.3, false)]
    [InlineData(1.2, false)]
    [InlineData(2.1, false)]
    [InlineData(3.0, false)]
    [InlineData(4.5, false)]
    [InlineData(1.5, true)]
    [InlineData(4.5, true)]
    public void TheOrbDrawsEachBeatInsideItsSlot(double t, bool faster)
    {
        using var host = FakeDesktopHost.Begin(_clock);
        var slot = SKRect.Create(100, 200, 276, 276);
        using OrbScene scene = OrbScene.Create((width, height) => SKSurface.Create(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul)));
        using SKSurface target = SKSurface.Create(new SKImageInfo(SceneDrawing.Width, SceneDrawing.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
        target.Canvas.Clear(SKColors.Black);
        BootShow show = Show();
        show.FollowMotion(!faster);
        show.Ready(0, static () => true);

        for (int frame = 0; frame < 3; frame++)
        {
            scene.Draw(target.Canvas, t + (frame * Frame), slot, show.Advance(t + (frame * Frame)));
        }

        using SKImage image = target.Snapshot();
        using SKBitmap pixels = SKBitmap.FromImage(image);
        pixels.GetPixel((int)slot.MidX, (int)slot.MidY).Should().NotBe(SKColors.Black, "the core is lit at the slot's centre");
        pixels.GetPixel(98, (int)slot.MidY).Should().Be(SKColors.Black, "the orb stays inside its slot");
        pixels.GetPixel(512, 600).Should().Be(SKColors.Black, "the orb stays inside its slot");
    }

    [Fact]
    public void AnOrbWithNoLightDrawsNothing()
    {
        using OrbScene scene = OrbScene.Create((width, height) => SKSurface.Create(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul)));
        using SKSurface target = SKSurface.Create(new SKImageInfo(64, 64, SKColorType.Bgra8888, SKAlphaType.Premul));
        target.Canvas.Clear(SKColors.Black);

        scene.Draw(target.Canvas, 0, SKRect.Create(64, 64), Show().Advance(0));

        using SKImage image = target.Snapshot();
        using SKBitmap pixels = SKBitmap.FromImage(image);
        pixels.Pixels.Should().OnlyContain(pixel => pixel == SKColors.Black, "the first beat fades in from no light");
    }

    [Fact]
    public void TheFramesNeedAShowAndReadyNeedsTheFrameClock()
    {
        using var host = FakeDesktopHost.Begin(_clock);
        Action noShow = () => DesktopFrames.Create(host.Window, RecordingPipeline.Create(), FrameStatistics.Create(), null!, composition: null);
        noShow.Should().Throw<ArgumentNullException>().WithParameterName("show");

        DesktopFrames frames = host.CreateFrames(RecordingPipeline.Create(), FrameStatistics.Create(), Show());
        Action early = () => frames.PlanFinish(0, static () => true);
        early.Should().Throw<InvalidOperationException>();
    }

    /// <summary>A stored look is the approved look, each channel to the stored float's precision.</summary>
    private static void ShouldMatch(OrbLook stored, OrbLook approved)
    {
        stored.Radius.Should().BeApproximately(approved.Radius, Stored);
        stored.Density.Should().BeApproximately(approved.Density, Stored);
        stored.Filaments.Should().BeApproximately(approved.Filaments, Stored);
        stored.Core.Should().BeApproximately(approved.Core, Stored);
        stored.Morph.Should().BeApproximately(approved.Morph, Stored);
        stored.Jitter.Should().BeApproximately(approved.Jitter, Stored);
        stored.Fade.Should().BeApproximately(approved.Fade, Stored);
    }

    /// <summary>A time on the walk's clock from the show's start is a shared keyframe: a whole number of 20-frame steps.</summary>
    private static void ShouldBeShared(double seconds)
    {
        double steps = seconds / (2 * Step);
        steps.Should().BeApproximately(Math.Round(steps), 1e-6, "{0} s is a shared keyframe", seconds);
    }

    private static void Play(BootShow show, double from, double to)
    {
        for (double seconds = from; seconds <= to; seconds += Frame)
        {
            _ = show.Advance(seconds);
        }
    }

    private static BootShow Show() => BootShow.Create();
}
