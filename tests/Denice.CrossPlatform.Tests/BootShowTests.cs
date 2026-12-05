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
/// The boot show on every OS: the approved beats and their minimum holds, played as the stored clips (lead-in, mark loops of
/// 10 to 30 frames, jitter to start), readiness driving the jitter and its sound at the next return to the mark, the show's
/// end, reduced motion, and the orb drawn in the show's look from the window's first frame. The show plans its sound at
/// ready; the run's frames hand it to the mixer on each test's fake host, which plays it at its planned moment whether or
/// not a frame is drawn (its end on the start's timeline is the desktop run's, in <see cref="DesktopRunTests"/>).
/// </summary>
public sealed class BootShowTests
{
    private const double Frame = 1.0 / 60;
    private const double Lead = 0.08;
    private const double LongestLoop = 30.0 / 60;
    private const double Stored = 1e-6;
    private readonly FakeTimeProvider _clock = new(PacingClock.RunStart);

    [Fact]
    public void AFastStartStillHoldsTheMarkForItsMinimumThenPlaysStraightThrough()
    {
        BootShow show = Show();
        Play(show, 0, 0.3);

        show.Ready(0.3);
        Play(show, 0.3, BootShow.JitterFrom - Frame);

        show.JitterAt.Should().BeApproximately(BootShow.JitterFrom, 1e-9, "ready at 0.3 s still shows the mark until 2.0 s, the lead-in's end");
        ShouldMatch(show.Advance(BootShow.JitterFrom - Frame).Look, BootShow.LookAt(BootShow.JitterFrom - Frame, reduced: false));
        show.Advance(BootShow.JitterFrom).Look.Jitter.Should().Be(1, "the jitter starts at its beat");
        show.Sound.Should().BeSameAs(HostSound.Inviting);
        show.SoundAt.Should().BeApproximately(BootShow.JitterFrom - Lead, 1e-9, "the sound starts its 0.08 s lead before the jitter");
        show.Advance(BootShow.End - Frame);
        show.Finished.Should().BeFalse();
        show.Advance(BootShow.End);
        show.Finished.Should().BeTrue();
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
        held.Still.Should().BeFalse("the held mark is a live core mode: the orb keeps moving around it");
        pose.Edge.Should().BeGreaterThanOrEqualTo(0, "the hold plays a stored mark loop");
        show.Sound.Should().BeNull("ready has not reached the show");
        show.SoundAt.Should().Be(double.PositiveInfinity);

        show.Ready(8);
        show.JitterAt.Should().BeGreaterThanOrEqualTo(8 + Lead, "the sound's surge leads the jitter as on the page");
        show.JitterAt.Should().BeLessThan(8 + Lead + (2 * LongestLoop), "the jitter starts at a return to the mark within a loop or two");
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
        show.Ready(3);
        double soundAt = show.SoundAt;
        show.Ready(5);
        show.JitterAt.Should().BeInRange(3 + Lead, 3 + Lead + (2 * LongestLoop));
        show.SoundAt.Should().Be(soundAt);

        Play(show, 0, 10);

        show.Finished.Should().BeTrue();
    }

    [Fact]
    public void TheBeatsAreTheApprovedAnimationsLooks()
    {
        BootShow.LookAt(0, reduced: false).Fade.Should().Be(0, "the tight orb fades in over its first 0.25 s");
        BootShow.LookAt(0.3, reduced: false).Should().Be(OrbLook.Tight);
        BootShow.LookAt(1.2, reduced: false).Should().Be(OrbLook.Tight with { Radius = 0.75, Morph = 1, Filaments = 0.1 }, "the core has become the mark by 1.15 s");
        BootShow.LookAt(2.0, reduced: false).Should().Be(OrbLook.Tight with { Radius = 0.75, Morph = 1, Filaments = 0.25, Jitter = 1 });
        BootShow.LookAt(2.3, reduced: false).Morph.Should().Be(0, "the mark has gone by the end of the jitter");
        BootShow.LookAt(BootShow.IdleFrom + 0.01, reduced: false).Should().Be(OrbLook.Idle, "the orb is at idle from 3.9 s");
        BootShow.LookAt(BootShow.End, reduced: false).Should().Be(OrbLook.Idle);
    }

    [Fact]
    public void ReducedMotionHasNoJitterNothingMovesAndEachChangeIsAFade()
    {
        BootShow show = Show();
        show.FollowMotion(true);
        show.Ready(1);
        show.FollowMotion(false);

        for (double seconds = 0; seconds <= BootShow.End + 1; seconds += Frame)
        {
            OrbLook look = show.Advance(seconds).Look;
            look.Jitter.Should().Be(0);
            look.Still.Should().BeTrue("the preference at ready stays for the rest of the show");
        }

        show.Sound.Should().BeSameAs(HostSound.InvitingReduced, "the preference at ready chooses the sound");
        show.Finished.Should().BeTrue();
        BootShow.LookAt(0.65, reduced: true).Fade.Should().BeLessThan(1, "the tight orb fades out before the mark");
        BootShow.LookAt(1.5, reduced: true).Should().Be(OrbLook.Tight with { Radius = 0.75, Morph = 1, Filaments = 0.1, Still = true });
        BootShow.LookAt(BootShow.End, reduced: true).Should().Be(OrbLook.Idle with { Still = true });
    }

    [Fact]
    public void BeforeReadyTheShowFollowsThePagesMotionPreference()
    {
        BootShow show = Show();

        show.FollowMotion(true);
        show.Advance(1).Look.Still.Should().BeTrue();
        show.FollowMotion(false);
        show.Advance(1.1).Look.Still.Should().BeFalse();
    }

    [Fact]
    public void ItNeedsItsSounds()
    {
        Action noSound = () => BootShow.Create(null!, HostSound.InvitingReduced);
        Action noReduced = () => BootShow.Create(HostSound.Inviting, null!);

        noSound.Should().Throw<ArgumentNullException>();
        noReduced.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void TheFramesDrawTheShowFromTheFirstFrameAndReadyStartsItsJitterAndSound()
    {
        using var host = FakeDesktopHost.Begin(_clock);
        FrameStatistics statistics = FrameStatistics.Create();
        using DesktopFrames frames = DesktopFrames.Create(host.Window, RecordingPipeline.Create(), statistics, BootShow.Create(), composition: null);
        frames.Start(encoders: null);

        FakeDesktopWindow.Presentation first = host.Window.Presented.Single();
        first.OrbSlot.Should().Be(SKRect.Create(374, 246, 276, 276), "the orb is drawn from the first frame in the None slot");
        ShouldMatch(first.Look, BootShow.LookAt(0, reduced: false));

        _clock.Advance(TimeSpan.FromSeconds(3));
        frames.Render();
        host.Window.Presented[^1].Look.Morph.Should().Be(1, "the mark holds until ready");
        statistics.ShowReadySeconds.Should().BeNull("ready has not reached the show");
        frames.Ready();
        frames.ShowFinished.Should().BeFalse();
        BootShow planned = BootShow.Create();
        planned.Ready(3);
        statistics.ShowReadySeconds.Should().Be(3, "the statistics keep when ready reached the show on the frame clock");
        statistics.ShowJitterSeconds.Should().Be(planned.JitterAt, "and the jitter the show's rule puts after it");
        _clock.Advance(TimeSpan.FromSeconds(Frame));
        frames.Ready();
        statistics.ShowReadySeconds.Should().Be(3, "only the first ready counts");
        for (int frame = 0; frame < 60 && !(host.Window.Presented[^1].Look.Jitter > 0); frame++)
        {
            _clock.Advance(TimeSpan.FromSeconds(Frame));
            frames.Render();
        }

        host.Window.Presented[^1].Look.Jitter.Should().BePositive("the jitter follows ready at the next return to the mark");
        host.Sounds.Should().ContainSingle().Which.Should().BeSameAs(HostSound.Inviting);

        _clock.Advance(TimeSpan.FromSeconds(2.5));
        frames.Render();
        frames.ShowFinished.Should().BeTrue();
        host.Window.Presented[^1].Look.Should().Be(OrbLook.Idle);
    }

    [Fact]
    public void TheSoundStartsAtItsPlannedSampleThoughNoFrameIsDrawnAcrossIt()
    {
        using var host = FakeDesktopHost.Begin(_clock);
        using DesktopFrames frames = DesktopFrames.Create(host.Window, RecordingPipeline.Create(), FrameStatistics.Create(), BootShow.Create(), composition: null);
        long origin = FrameClock.Nanoseconds(_clock.GetTimestamp());
        frames.Start(encoders: null);
        _clock.Advance(TimeSpan.FromSeconds(3));
        frames.Ready();
        int drawn = host.Window.Presented.Count;
        BootShow planned = BootShow.Create();
        planned.Ready(3);

        host.SoundStarts.Should().ContainSingle("the mixer played the sound with no frame drawn after ready")
            .Which.Should().BeCloseTo(origin + (long)Math.Round(planned.SoundAt * 1e9), 1_000_000_000 / MixerCore.SampleRate, "it starts at the sample of its planned moment on the frame clock, its lead before the jitter");
        host.Sounds.Should().ContainSingle().Which.Should().BeSameAs(HostSound.Inviting);
        host.Window.Presented.Should().HaveCount(drawn, "no frame was drawn across the planned moment");
    }

    [Theory]
    [InlineData(0.3, false)]
    [InlineData(1.2, false)]
    [InlineData(2.1, false)]
    [InlineData(3.0, false)]
    [InlineData(4.5, false)]
    [InlineData(1.5, true)]
    [InlineData(4.5, true)]
    public void TheOrbDrawsEachBeatInsideItsSlot(double t, bool reduced)
    {
        using var host = FakeDesktopHost.Begin(_clock);
        var slot = SKRect.Create(100, 200, 276, 276);
        using OrbScene scene = OrbScene.Create((width, height) => SKSurface.Create(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul)));
        using SKSurface target = SKSurface.Create(new SKImageInfo(OrbScene.Width, OrbScene.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
        target.Canvas.Clear(SKColors.Black);
        BootShow show = Show();
        show.FollowMotion(reduced);
        show.Ready(0);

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

        using DesktopFrames frames = DesktopFrames.Create(host.Window, RecordingPipeline.Create(), FrameStatistics.Create(), Show(), composition: null);
        Action early = frames.Ready;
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
        stored.Still.Should().Be(approved.Still);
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
