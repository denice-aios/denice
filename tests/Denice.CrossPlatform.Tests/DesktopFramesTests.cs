// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Browser;
using Denice.Desktop.Frames;
using Denice.Desktop.Recording;
using Denice.Desktop.Startup;
using FluentAssertions;
using SkiaSharp;
using Xilium.CefGlue;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The frames' picture hand-over on every OS, over the fake window and its GPU (frame-ownership design §4 and decision 4):
/// imports go into free pictures and the frames draw the latest finished one; an import waits, holding nothing, for the
/// oldest retiring picture only when the GPU is two frames behind, and fails when it never comes free; a failed import
/// gives its picture back; the screen is skipped while two frames are unfinished, and every slot is still drawn; and no
/// window call is ever made under the frames' lock.
/// </summary>
public sealed class DesktopFramesTests : IDisposable
{
    private const nint PageTexture = 0x1000;
    private readonly PacingClock _clock = new();

    public void Dispose() => _clock.Dispose();

    [Fact]
    public void ARecordingWritesItsMoviesOrigin_OnTheClock_AsItStarts()
    {
        using var host = FakeDesktopHost.Begin(_clock);
        DesktopFrames frames = host.CreateFrames(RecordingPipeline.Create(), FrameStatistics.Create(), BootShow.Create());

        frames.Start(() =>
        {
            host.Encoder.Start("movie.mp4", new SKSizeI(16, 16), FrameClock.DefaultFramesPerSecond);
            return host.Encoder;
        });

        host.Console.Output.Split('\n').Where(line => line.StartsWith("recording origin ", StringComparison.Ordinal)).Should().ContainSingle()
            .Which.Should().MatchRegex(@"^recording origin timestamp=\d+ frequency=" + _clock.TimestampFrequency.ToString(System.Globalization.CultureInfo.InvariantCulture) + @" ms=\d+$");
    }

    [Fact]
    public void ARunWithoutARecording_WritesNoOrigin()
    {
        using var host = FakeDesktopHost.Begin(_clock);
        DesktopFrames frames = host.CreateFrames(RecordingPipeline.Create(), FrameStatistics.Create(), BootShow.Create());

        frames.Start(encoders: null);

        host.Console.Output.Should().NotContain("recording origin");
    }

    [Fact]
    public void ImportsGoIntoFreePicturesAndTheFramesDrawTheLatestFinishedOne()
    {
        using var host = FakeDesktopHost.Begin(_clock);
        DesktopFrames frames = host.CreateFrames(RecordingPipeline.Create(), FrameStatistics.Create(), BootShow.Create());
        frames.Start(encoders: null);

        Import(frames, SKRect.Create(100, 100));
        Import(frames, SKRect.Create(200, 200));
        NextSlot(frames);

        host.Window.Imports.Select(import => import.Picture).Should().Equal(0, 1);
        host.Window.Presented[^1].PageSource.Should().Be(new PictureSource(1, SKRect.Create(200, 200)), "the latest finished picture wins");
        Import(frames, SKRect.Create(300, 300));
        host.Window.Imports[^1].Picture.Should().Be(0, "the replaced ready picture was never shown, so it was free again");
        host.Window.LockedCalls.Should().BeEmpty();
    }

    [Fact]
    public void AnImportWaitsWithoutTheLockForTheOldestRetiringPictureWhenTheGpuIsTwoFramesBehind()
    {
        using var host = FakeDesktopHost.Begin(_clock);
        DesktopFrames frames = host.CreateFrames(RecordingPipeline.Create(), FrameStatistics.Create(), BootShow.Create());
        frames.Start(encoders: null);
        host.Window.HoldGpu = true;
        FillEveryPicture(frames);

        // The GPU finishes the held frames only after the waiting import has read its signal a few times.
        int reads = 0;
        host.Window.OnCompletedFramesRead = () =>
        {
            frames.HoldsLock.Should().BeFalse("the signal is read outside the lock");
            if (++reads == 10)
            {
                host.Window.FinishGpu();
            }
        };
        Import(frames, SKRect.Create(400, 400));

        reads.Should().BeGreaterThanOrEqualTo(10, "no picture was free until the GPU finished the oldest retiring one's frame");
        host.Window.Imports[^1].Picture.Should().Be(0, "picture 0 retired first");
        host.Window.LockedCalls.Should().BeEmpty();
    }

    [Fact]
    public void AnImportFailsWhenNoPictureComesFreeInTime()
    {
        using var host = FakeDesktopHost.Begin(_clock);
        DesktopFrames frames = host.CreateFrames(RecordingPipeline.Create(), FrameStatistics.Create(), BootShow.Create());
        frames.Start(encoders: null);
        host.Window.HoldGpu = true;
        FillEveryPicture(frames);
        int imports = host.Window.Imports.Count;

        FluentActions.Invoking(() => Import(frames, SKRect.Create(400, 400))).Should().Throw<BrowserFrameException>()
            .WithMessage("No Page picture came free: the GPU did not finish frame * within 10 s (the browser GPU copy timeout).");
        host.Window.Imports.Should().HaveCount(imports, "nothing was copied");
    }

    [Fact]
    public void AFailedImportGivesItsPictureBackUnseen()
    {
        using var host = FakeDesktopHost.Begin(_clock);
        DesktopFrames frames = host.CreateFrames(RecordingPipeline.Create(), FrameStatistics.Create(), BootShow.Create());
        frames.Start(encoders: null);
        host.Window.ImportFailure = new BrowserFrameException("refused");

        FluentActions.Invoking(() => Import(frames, SKRect.Create(100, 100))).Should().Throw<BrowserFrameException>();
        host.Window.ImportFailure = null;
        Import(frames, SKRect.Create(100, 100));
        NextSlot(frames);

        frames.HasPage.Should().BeTrue();
        host.Window.Imports.Single().Picture.Should().Be(0, "the failed import's picture is free again");
        host.Window.Presented[^1].PageSource.Should().Be(new PictureSource(0, SKRect.Create(100, 100)));
    }

    [Fact]
    public void TheScreenIsSkippedWhileTwoFramesAreUnfinishedAndEverySlotIsStillDrawn()
    {
        using var host = FakeDesktopHost.Begin(_clock);
        FrameStatistics statistics = FrameStatistics.Create();
        DesktopFrames frames = host.CreateFrames(RecordingPipeline.Create(), statistics, BootShow.Create());
        frames.Start(encoders: null);
        host.Window.HoldGpu = true;

        for (int slot = 0; slot < 5; slot++)
        {
            NextSlot(frames);
        }

        host.Window.Presented.Select(frame => frame.ToScreen).Should().Equal(true, true, true, false, false, false);
        host.Window.FinishGpu();
        NextSlot(frames);
        host.Window.Presented[^1].ToScreen.Should().BeTrue("the GPU caught up");
        statistics.Frames.Should().Be(7, "every slot was drawn, on screen or not");
        host.Window.Signals.Should().HaveCount(7, "every drawn frame is signalled");
    }

    [Fact]
    public void SkippedClockSlotsDoNotCountAsUnfinishedGpuFrames()
    {
        using var host = FakeDesktopHost.Begin(_clock);
        DesktopFrames frames = host.CreateFrames(RecordingPipeline.Create(), FrameStatistics.Create(), BootShow.Create());
        frames.Start(encoders: null);
        host.Window.HoldGpu = true;

        _clock.Advance(TimeSpan.FromMilliseconds(50));
        NextSlot(frames);
        NextSlot(frames);
        NextSlot(frames);

        host.Window.Presented.Select(frame => frame.ToScreen).Should().Equal(true, true, true, false);
    }

    [Fact]
    public void AFrameItsPresentHeldBackIsReportedWithThePresentsTime()
    {
        using var host = FakeDesktopHost.Begin(_clock);
        FrameStatistics statistics = FrameStatistics.Create();
        DesktopFrames frames = host.CreateFrames(RecordingPipeline.Create(), statistics, BootShow.Create());
        frames.Start(encoders: null);
        NextSlot(frames);

        // One present blocks for 300 ms, as the macOS runner's did in the slide of #250: the next frame comes 317 ms on.
        host.Window.DuringPresent = () =>
        {
            host.Window.DuringPresent = null;
            _clock.Advance(TimeSpan.FromMilliseconds(300));
        };
        NextSlot(frames);
        NextSlot(frames);

        statistics.Describe(null).Should().Contain(
            "then posted work + waiting for the next frame): 0.034-0.351 s 317 ms = 0 + 300 to screen + 0 + 0 + 17; ",
            "the longest interval comes first, and its time is the earlier frame's present followed by the wait for the next slot");
    }

    [Fact]
    public void FreshFramesBeforeTheCoinsTurnEnds_ShowNoFinishedTurn_UntilAFrameOnScreenLaysItOut()
    {
        using var host = FakeDesktopHost.Begin(_clock);
        DesktopFrames frames = host.CreateFrames(RecordingPipeline.Create(), FrameStatistics.Create(), BootShow.Create());
        frames.Start(encoders: null);
        NextSlot(frames);
        FinishPlan plan = frames.PlanFinish(frames.Seconds, static () => false) ?? throw new InvalidOperationException("The finish was not planned.");
        IFinalAnimation animation = frames.FinalAnimation(plan);
        double turnEnds = plan.JitterAt - BootShow.CoinStillSeconds;
        while (frames.Seconds + 0.017 < turnEnds)
        {
            NextSlot(frames);
        }

        animation.BehindNanoseconds.Should().BeLessThanOrEqualTo(animation.AllowedBehindNanoseconds, "every slot is drawn on screen");
        animation.TurnShown.Should().BeFalse("no frame has yet laid out the coin's turn finished");
        frames.FinalAnimation(plan with { JitterAt = plan.JitterAt + 1 }).TurnShown.Should().BeFalse();
        frames.FinalAnimation(plan with { Plan = plan.Plan + 1 }).TurnShown.Should().BeFalse();

        NextSlot(frames);
        NextSlot(frames);

        animation.TurnShown.Should().BeTrue("a frame on screen laid out the turn finished");
        frames.FinalAnimation(plan with { JitterAt = plan.JitterAt + 1 }).TurnShown.Should().BeFalse("only its own plan's turn counts");
        frames.FinalAnimation(plan with { Plan = plan.Plan + 1 }).TurnShown.Should().BeFalse("only its own plan's turn counts");
    }

    [Fact]
    public void AFrameLaidOutForAWithdrawnPlan_ShowsNoTurnForTheNextPlan_ThoughItReachesTheScreenAfterTheReplan()
    {
        // The first attempt's plan is withdrawn and the second's made while a frame laid out for the first, its coin's turns
        // done, is being presented: that frame proves nothing for either plan, whatever their jitter times.
        using var host = FakeDesktopHost.Begin(_clock);
        DesktopFrames frames = host.CreateFrames(RecordingPipeline.Create(), FrameStatistics.Create(), BootShow.Create());
        frames.Start(encoders: null);
        NextSlot(frames);
        FinishPlan first = frames.PlanFinish(frames.Seconds, static () => false) ?? throw new InvalidOperationException("The finish was not planned.");
        while (frames.Seconds + 0.017 < first.JitterAt - BootShow.CoinStillSeconds)
        {
            NextSlot(frames);
        }

        var replanned = new List<FinishPlan>();
        int presents = 0;
        host.Window.DuringPresent = () =>
        {
            if (++presents == 2)
            {
                frames.WithdrawFinish().Should().BeTrue();
                replanned.Add(frames.PlanFinish(frames.Seconds, static () => false) ?? throw new InvalidOperationException("The finish was not planned again."));
            }
        };
        NextSlot(frames);
        NextSlot(frames);
        FinishPlan next = replanned.Should().ContainSingle("the plan was withdrawn and made again while the frame was presented").Subject;

        frames.FinalAnimation(first).TurnShown.Should().BeFalse("its plan was withdrawn");
        frames.FinalAnimation(next).TurnShown.Should().BeFalse("the frame on screen was laid out for the withdrawn plan");
        frames.FinalAnimation(next with { JitterAt = first.JitterAt }).TurnShown.Should().BeFalse("a plan is known by its identity, not its jitter time");

        host.Window.DuringPresent = null;
        while (frames.Seconds < next.JitterAt - BootShow.CoinStillSeconds + 0.034)
        {
            NextSlot(frames);
        }

        frames.FinalAnimation(next).TurnShown.Should().BeTrue("a frame on screen laid out the second plan's turns done");
        frames.FinalAnimation(first).TurnShown.Should().BeFalse();
    }

    [Fact]
    public void FramesDrawnOffScreenThroughTheCoinsTurnEnd_ShowNoFinishedTurn()
    {
        using var host = FakeDesktopHost.Begin(_clock);
        DesktopFrames frames = host.CreateFrames(RecordingPipeline.Create(), FrameStatistics.Create(), BootShow.Create());
        frames.Start(encoders: null);
        NextSlot(frames);
        FinishPlan plan = frames.PlanFinish(frames.Seconds, static () => false) ?? throw new InvalidOperationException("The finish was not planned.");
        IFinalAnimation animation = frames.FinalAnimation(plan);
        host.Window.HoldGpu = true;

        while (frames.Seconds < plan.JitterAt)
        {
            NextSlot(frames);
        }

        host.Window.Presented[^1].ToScreen.Should().BeFalse("the held-back GPU keeps every later slot off the screen");
        animation.TurnShown.Should().BeFalse("slots drawn but never submitted to the screen show nothing");
        animation.BehindNanoseconds.Should().BeGreaterThan(animation.AllowedBehindNanoseconds);
    }

    private static void Import(DesktopFrames frames, SKRect visible) =>
        frames.Import(BrowserLayer.Page, new FakeFrame(PageTexture), CefColorType.Bgra8888, (int)visible.Width, (int)visible.Height, visible);

    private void NextSlot(DesktopFrames frames)
    {
        _clock.Advance(TimeSpan.FromMilliseconds(17));
        frames.Render().Should().BeTrue();
    }

    /// <summary>Leaves one picture on screen and two retiring after frames the held-back GPU has not finished.</summary>
    private void FillEveryPicture(DesktopFrames frames)
    {
        for (int picture = 0; picture < LayerPictures.Count; picture++)
        {
            Import(frames, SKRect.Create(100, 100));
            NextSlot(frames);
        }
    }
}
