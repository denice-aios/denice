// Copyright (c) Denice.ai. All rights reserved.

using System.Numerics;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Desktop.Boot;
using Denice.Desktop.Frames;
using Denice.TestHelpers;
using FluentAssertions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The orb's display stack as the frames play it, on every OS (<see cref="OrbStage"/>, <see cref="OrbStack"/>,
/// <see cref="IOrbDisplay"/>): the boot show is the first showing and the idle orb the floor; a showing waits its turn,
/// gathers at a shared keyframe, holds for its hold once formed and releases; a showing asked before the boot show's opening
/// has ended is turned into straight from the jitter, the boot show holding at the jitter's keyframe while it is still made,
/// no longer than the opening, and one asked after it gathers from the idle orb; the next showing waiting is changed into
/// straight from the one before; the highest priority goes first and first come first served within one; a higher
/// priority cuts in and the showing it cuts expires as Interrupted; cancelling ends a waiting showing at once and a shown
/// one at the next shared keyframe; what cannot be shown is refused with its reason; a logo that flips turns its coin half
/// a turn during its hold; a held text sways; Degraded is a modifier over all of it; the orb never jumps; each state
/// writes its run-output line; a boot logo that cannot be shown falls back to the AAIE mark with its line; and each
/// figure is disposed by its one owner: the stage once no pose shows it (after the boot show's flip, and after a change
/// into the next showing), the stage at its end for what it still shows, and the stack for what never left it.
/// </summary>
public sealed class OrbStageTests : IDisposable
{
    private const double Frame = 1.0 / OrbOpening.FramesPerSecond;
    private readonly RecordingConsole _console = new();
    private readonly TestLayer _layer;
    private readonly List<Played> _played = [];
    private OrbStage? _stage;
    private OrbShowing? _boot;
    private Action<string>? _onLine;
    private long _frame;
    private bool _down;

    public OrbStageTests()
    {
        var time = new FakeTimeProvider();
        _layer = TestLookup.Begin(Unfaked.Production)
            .Use<IConsole>(new HookedConsole(_console.Console, () => _onLine))
            .Use(TestRunClock.Create(time))
            .Shared(_ => new OrbStack())
            .Use<IOrbDisplay>(new OrbDisplay())
            .Use(FigureFiles.Of(("logo.json", BootAssets.Read(BootAssets.Coin))));
    }

    private static OrbGraph Graph => OrbMotion.Stored.Graph;

    private double Now => _frame * Frame;

    /// <inheritdoc />
    public void Dispose()
    {
        _stage?.Dispose();
        _layer.Dispose();
    }

    [Fact]
    public async Task TheBootShowIsTheFirstShowing_ThenTheIdleOrbIsTheFloor()
    {
        Task<OrbShowingResult> boot = Boot();

        boot.IsCompleted.Should().BeTrue("the boot showing ends as the boot show finishes");
        (await boot).End.Should().Be(OrbShowingEnd.Shown);
        Lines("showing=1 ").Should().Equal("kind=flip priority=boot state=queued", "kind=flip priority=boot state=forming", "kind=flip priority=boot state=formed", "kind=flip priority=boot state=releasing", $"kind=flip priority=boot state=ended end=shown held-ms={(long)(await boot).Held.TotalMilliseconds}");
        PlayFor(5);
        After(_played.Count - 300).Should().OnlyContain(played => Clip(played) == OrbClip.Idle && played.Pose.Figure == null, "with nothing asked the idle orb walks its ring");
    }

    [Fact]
    public async Task AShowingAskedOfTheIdleOrb_GathersAtASharedKeyframe_HoldsForItsHoldOnceFormed_AndThenReleases()
    {
        await Boot();
        Task<OrbShowingResult> text = Show(new OrbText("Hi", OrbFont.NotoSans), 1, OrbPriority.Normal);

        PlayFor(4);

        Played gather = _played.First(played => Clip(played) == OrbClip.Gather);
        Played formed = _played.First(played => Clip(played) == OrbClip.Hold);
        Played release = _played.First(played => Clip(played) == OrbClip.Release);
        (gather.Pose.Key % OrbGraph.SharedEvery).Should().Be(0, "it begins on a shared keyframe");
        (formed.Seconds - gather.Seconds).Should().BeApproximately(OrbShowingBeats.GatherSeconds, Frame);
        (release.Seconds - formed.Seconds).Should().BeInRange(1 - Frame, 1 + (OrbGraph.SharedEvery * OrbGraph.KeySeconds), "it holds for its hold, to the shared keyframe after");
        _played.Where(played => Clip(played) == OrbClip.Gather || Clip(played) == OrbClip.Hold).Should().OnlyContain(played => played.Pose.Figure != null && played.Pose.Figure.Sways);
        text.IsCompleted.Should().BeTrue();
        OrbShowingResult result = await text;
        result.End.Should().Be(OrbShowingEnd.Shown);
        result.Held.TotalSeconds.Should().BeGreaterThanOrEqualTo(1 - 1e-6);
        After(_played.Count - 30).Should().OnlyContain(played => Clip(played) == OrbClip.Idle, "back on the idle ring");
        Lines("showing=2 ").Should().Equal("kind=text priority=normal state=queued", "kind=text priority=normal state=forming", "kind=text priority=normal state=formed", "kind=text priority=normal state=releasing", $"kind=text priority=normal state=ended end=shown held-ms={(long)result.Held.TotalMilliseconds}");
    }

    [Fact]
    public async Task AShowingWaitingAsTheMarkLeaves_IsFormedStraightFromTheJitter_WithNoOpeningIntoIdle()
    {
        Task<OrbShowingResult> text = Show(new OrbText("myDenice", OrbFont.Lexend), 2, OrbPriority.Normal);
        Task<OrbShowingResult> boot = Boot();

        PlayFor(4);

        boot.IsCompleted.Should().BeTrue("the boot showing ends as the orb is handed to the showing");
        (await boot).End.Should().Be(OrbShowingEnd.Shown);
        int jitter = _played.FindIndex(played => Clip(played) == OrbClip.JitterToStart);
        int handed = _played.FindIndex(played => Clip(played) == OrbClip.JitterToFigure);
        int formed = _played.FindIndex(played => Clip(played) == OrbClip.Hold);
        handed.Should().BeGreaterThan(jitter, "the jitter plays first, as today");
        (_played[handed].Seconds - _played[jitter].Seconds).Should().BeApproximately(OrbGraph.SharedEvery * OrbGraph.KeySeconds, Frame, "the mark has left by the jitter's first shared keyframe");
        _played.Skip(jitter).Take(formed - jitter).Should().NotContain(played => Clip(played) == OrbClip.Idle, "no opening into the idle orb between the jitter and the figure");
        (_played[formed].Seconds - _played[handed].Seconds).Should().BeApproximately(OrbShowingBeats.GatherSeconds, Frame, "formed in a gather's time");
        _played.Skip(handed).Take(formed - handed).Should().OnlyContain(played => played.Pose.Figure != null && played.Pose.Figure.Sways);
        _played[handed].Pose.Look.Core.Should().BeGreaterThan(0.9, "the jitter's living core becomes the figure");
        _played[formed].Pose.Look.Morph.Should().Be(1);
        _played[formed].Pose.Look.Radius.Should().BeGreaterThan(_played[handed].Pose.Look.Radius, "the sphere opens as the boot show's does meanwhile");
        Lines("showing=1 ").Should().Contain("kind=text priority=normal state=formed");
        (await text).End.Should().Be(OrbShowingEnd.Shown);
        _console.Output.Should().NotContain("state=ended end=shown held-ms=0", "the boot showing held its mark");
    }

    [Fact]
    public async Task AShowingAskedBeforeTheOpeningEnds_ButStillBeingMade_IsWaitedFor_AndFormedStraightFromTheJitter()
    {
        BootShow show = Start();
        ServiceLookup.Get<OrbStack>().Making();
        PlayUntil(() => Now >= show.JitterAt + 0.8);
        ServiceLookup.Get<OrbStack>().Made();
        Task<OrbShowingResult> text = Show(new OrbText("myDenice", OrbFont.Lexend), 2, OrbPriority.Normal);

        PlayFor(4);

        int jitter = _played.FindIndex(played => Clip(played) == OrbClip.JitterToStart);
        int handed = _played.FindIndex(played => Clip(played) == OrbClip.JitterToFigure);
        int formed = _played.FindIndex(played => Clip(played) == OrbClip.Hold);
        handed.Should().BeGreaterThan(jitter);
        _played[handed].Seconds.Should().BeGreaterThan(show.JitterAt + 0.8 - Frame, "the turn waits until the showing is on the stack");
        _played.Skip(jitter).Take(formed - jitter).Should().NotContain(played => Clip(played) == OrbClip.Idle, "the logo turns straight into the showing, with no opening into the idle orb");
        int held = _played.FindIndex(jitter, played => played.Seconds >= show.JitterAt + (OrbGraph.SharedEvery * OrbGraph.KeySeconds));
        _played.Skip(held).Take(handed - held).Select(played => played.Pose.Look).Distinct().Should().ContainSingle("the boot show holds still at the jitter's keyframe while it waits");
        Moves(_played.Skip(jitter).Take(formed - jitter + 1)).Morph.Should().BeLessThan(0.2, "nothing jumps when the wait ends");
        (await text).End.Should().Be(OrbShowingEnd.Shown);
        Lines("showing=1 ")[^1].Should().StartWith("kind=flip priority=boot state=ended end=shown", "the boot showing ends as the orb is handed to the showing");
    }

    [Fact]
    public void AShowingStillBeingMadeThatIsRefused_LetsTheBootShowOpenIntoTheIdleOrbFromWhereItHeld()
    {
        BootShow show = Start();
        ServiceLookup.Get<OrbStack>().Making();
        PlayUntil(() => Now >= show.JitterAt + 1);
        ServiceLookup.Get<OrbStack>().Made();

        PlayUntil(() => _stage!.Walking);
        PlayFor(1);

        int jitter = _played.FindIndex(played => Clip(played) == OrbClip.JitterToStart);
        _played.Skip(jitter).Should().OnlyContain(played => Clip(played) == OrbClip.JitterToStart || Clip(played) == OrbClip.Idle);
        _played[^1].Pose.Look.Should().Be(OrbLook.Idle);
        _played[^1].Seconds.Should().BeGreaterThan(show.JitterAt + 1 + (BootShow.End - BootShow.OpenFrom) - (2 * Frame), "the opening plays whole after the wait");
        Moves(_played.Skip(jitter)).Morph.Should().BeLessThan(0.2, "it goes on from where it held, with no jump");
    }

    [Fact]
    public void AShowingNeverMade_IsWaitedForNoLongerThanTheOpening_ThenTheBootShowOpensIntoTheIdleOrb()
    {
        BootShow show = Start();
        ServiceLookup.Get<OrbStack>().Making();

        PlayUntil(() => _stage!.Walking);

        double keyframe = show.JitterAt + (OrbGraph.SharedEvery * OrbGraph.KeySeconds);
        Now.Should().BeApproximately(keyframe + OrbStage.HandOffWait + (BootShow.End - BootShow.OpenFrom), 3 * Frame, "it held for the longest wait, then played the opening");
        ServiceLookup.Get<OrbStack>().Made();
    }

    [Fact]
    public async Task AShowingAskedAfterTheOpeningEnded_GathersFromTheIdleOrbAsToday()
    {
        await Boot();
        int finished = _played.Count;
        Task<OrbShowingResult> text = Show(new OrbText("myDenice", OrbFont.Lexend), 1, OrbPriority.Normal);

        PlayFor(4);

        After(finished).Should().NotContain(played => Clip(played) == OrbClip.JitterToFigure);
        After(finished).Should().Contain(played => Clip(played) == OrbClip.Gather, "it gathers from the idle ring");
        (await text).End.Should().Be(OrbShowingEnd.Shown);
    }

    [Fact]
    public async Task NothingWaitingAsTheMarkLeaves_OpensIntoTheIdleOrbAsToday()
    {
        await Boot();

        int jitter = _played.FindIndex(played => Clip(played) == OrbClip.JitterToStart);
        _played.Skip(jitter).Should().OnlyContain(played => Clip(played) == OrbClip.JitterToStart || Clip(played) == OrbClip.Idle);
        _played[^1].Pose.Look.Should().Be(OrbLook.Idle, "it opens into the idle orb, as today");
    }

    [Fact]
    public async Task TheNextShowingWaiting_IsChangedIntoStraightFromTheOneBefore_WithNoRelease()
    {
        Task<OrbShowingResult> logo = Show(new OrbLogo(null), 0.5, OrbPriority.Normal);
        Task<OrbShowingResult> text = Show(new OrbText("Denice", OrbFont.Lexend), 0.5, OrbPriority.Normal);
        await Boot();

        PlayFor(5);

        int firstHold = _played.FindIndex(played => Clip(played) == OrbClip.Hold);
        int firstRelease = _played.FindIndex(played => Clip(played) == OrbClip.Release);
        Played[] changing = [.. _played.Where(played => played.Pose.Previous is not null)];
        changing.Should().NotBeEmpty();
        changing.Should().OnlyContain(played => Clip(played) == OrbClip.Hold && played.Pose.Previous!.Value.Figure.Front == OrbFigureTests.AaieFront() && played.Pose.Figure!.Sways);
        (changing[^1].Seconds - changing[0].Seconds).Should().BeApproximately(OrbShowingBeats.ChangeSeconds - Frame, Frame);
        _played.Skip(firstHold).Take(firstRelease - firstHold).Should().OnlyContain(played => Clip(played) == OrbClip.Hold, "the figure became the next with no release between");
        (await logo).End.Should().Be(OrbShowingEnd.Shown);
        (await text).End.Should().Be(OrbShowingEnd.Shown);
    }

    [Fact]
    public async Task TheHighestPriorityGoesFirst_FirstComeFirstServedWithinOne()
    {
        Task<OrbShowingResult>[] asked =
        [
            Show(new OrbText("A", OrbFont.NotoSans), 0.2, OrbPriority.Ambient),
            Show(new OrbText("B", OrbFont.NotoSans), 0.2, OrbPriority.Normal),
            Show(new OrbText("C", OrbFont.NotoSans), 0.2, OrbPriority.Normal),
            Show(new OrbText("D", OrbFont.NotoSans), 0.2, OrbPriority.Alert),
        ];
        await Boot();

        PlayFor(8);

        _console.Output.Split('\n').Where(line => line.Contains("state=formed", StringComparison.Ordinal) && !line.Contains("boot", StringComparison.Ordinal))
            .Select(line => line.Split(' ')[1]).Should().Equal("showing=4", "showing=2", "showing=3", "showing=1");
        foreach (Task<OrbShowingResult> showing in asked)
        {
            (await showing).End.Should().Be(OrbShowingEnd.Shown);
        }
    }

    [Fact]
    public async Task AHigherPriority_CutsInAtTheNextSharedKeyframe_AndTheShowingItCutsExpires()
    {
        await Boot();
        Task<OrbShowingResult> normal = Show(new OrbText("Hi", OrbFont.NotoSans), 10, OrbPriority.Normal);
        PlayUntil(() => _played[^1].Pose.Previous is null && Clip(_played[^1]) == OrbClip.Hold);
        PlayFor(0.5);
        double asked = Now;
        OrbFigure cutFigure = _played[^1].Pose.Figure!;
        Task<OrbShowingResult> alert = Show(new OrbText("Alert", OrbFont.AtkinsonHyperlegibleNext), 0.5, OrbPriority.Alert);

        PlayFor(4);

        Played cut = _played.First(played => played.Seconds >= asked && played.Pose.Previous is not null);
        (cut.Seconds - asked).Should().BeLessThan(OrbGraph.SharedEvery * OrbGraph.KeySeconds, "it cuts in at the next shared keyframe");
        (cut.Pose.Key % OrbGraph.SharedEvery).Should().Be(0);
        OrbShowingResult cutShort = await normal;
        cutShort.End.Should().Be(OrbShowingEnd.Interrupted, "it expires and does not come back");
        cutShort.Held.TotalSeconds.Should().BeLessThan(10);
        (await alert).End.Should().Be(OrbShowingEnd.Shown);
        _played.Where(played => played.Seconds > cut.Seconds + OrbShowingBeats.ChangeSeconds).Should().NotContain(played => played.Pose.Figure == cutFigure, "the interrupted showing does not come back");
    }

    [Fact]
    public async Task Cancelling_EndsAWaitingShowingAtOnce_AndAShownOneAtTheNextSharedKeyframe()
    {
        using var waiting = new CancellationTokenSource();
        using var shown = new CancellationTokenSource();
        Task<OrbShowingResult> early = Show(new OrbText("A", OrbFont.NotoSans), 5, OrbPriority.Normal, waiting.Token);
        await waiting.CancelAsync();
        early.IsCompleted.Should().BeTrue("a waiting showing leaves the stack at once");
        (await early).End.Should().Be(OrbShowingEnd.Cancelled);

        await Boot();
        Task<OrbShowingResult> late = Show(new OrbText("B", OrbFont.NotoSans), 30, OrbPriority.Normal, shown.Token);
        PlayUntil(() => Clip(_played[^1]) == OrbClip.Hold);
        await shown.CancelAsync();
        double cancelled = Now;
        PlayFor(2);

        Played released = _played.First(played => Clip(played) == OrbClip.Release);
        (released.Seconds - cancelled).Should().BeLessThan((OrbGraph.SharedEvery * OrbGraph.KeySeconds) + Frame);
        (await late).End.Should().Be(OrbShowingEnd.Cancelled);
    }

    [Theory]
    [InlineData(OrbPriority.Boot, 1, "the boot priority is the boot show's alone")]
    [InlineData(OrbPriority.Normal, -1, "the hold is less than nothing")]
    public async Task WhatCannotBeShown_IsRefusedAtOnce_WithItsReason(OrbPriority priority, double seconds, string reason)
    {
        OrbShowingResult refused = await Show(new OrbLogo(null), seconds, priority);

        refused.Should().Be(new OrbShowingResult(OrbShowingEnd.Refused, TimeSpan.Zero, reason));
        _console.Output.Should().Contain($"state=ended end=refused held-ms=0 reason=\"{reason}\"");
    }

    [Fact]
    public async Task AFigureThatCannotBeMade_IsRefused_WithWhy()
    {
        (await Show(new OrbText("שלום", OrbFont.NotoSans), 1, OrbPriority.Normal)).Reason.Should().Contain("Hebrew needs shaping");
        (await Show(new OrbImage("missing.json"), 1, OrbPriority.Normal)).Reason.Should().Contain("missing.json");
    }

    [Fact]
    public async Task ALogoThatFlips_TurnsItsCoinHalfATurnDuringItsHold_AndHoldsUntilItHasFlipped()
    {
        await Boot();
        Task<OrbShowingResult> flip = Show(new OrbLogoFlip(new OrbLogo(null), new OrbLogo("logo.json")), 2, OrbPriority.Normal);

        PlayFor(6);

        Played[] held = [.. _played.Where(played => Clip(played) == OrbClip.Hold)];
        held[0].Pose.CoinTurns.Should().Be(0, "formed on its front");
        held[^1].Pose.CoinTurns.Should().BeApproximately(OrbShowingBeats.FlipTurns, 1e-6, "flipped to its back by the end of its hold");
        double turnsFrom = held.First(played => played.Pose.CoinTurns > 0).Seconds - held[0].Seconds;
        turnsFrom.Should().BeInRange(0.5 - Frame, 0.5 + (OrbGraph.SharedEvery * OrbGraph.KeySeconds), "about half way through its hold, less the flip");
        _played.Where(played => Clip(played) == OrbClip.Release).Should().OnlyContain(played => Math.Abs(played.Pose.CoinTurns - OrbShowingBeats.FlipTurns) < 1e-6, "it releases from its back");
        (await flip).Held.TotalSeconds.Should().BeGreaterThanOrEqualTo(2 - 1e-6);
    }

    [Fact]
    public async Task AHeldTextSways_ByAFewDegrees_FromStill()
    {
        await Boot();
        Task<OrbShowingResult> text = Show(new OrbText("Sway", OrbFont.OpenDyslexic), 4, OrbPriority.Normal);

        PlayFor(6);

        _played.Where(played => Clip(played) == OrbClip.Gather).Should().OnlyContain(played => played.Pose.Sway == 0, "still while it gathers");
        double[] sway = [.. _played.Where(played => Clip(played) == OrbClip.Hold).Select(played => played.Pose.Sway)];
        sway[0].Should().Be(0);
        sway.Max(Math.Abs).Should().BeInRange(1 * Math.PI / 180, (OrbShowingBeats.SwayDegrees * Math.PI / 180) + 1e-6);
        (await text).End.Should().Be(OrbShowingEnd.Shown);
    }

    [Fact]
    public async Task Degraded_IsAModifierOverAShowing_NeverAShowingOfItsOwn()
    {
        await Boot();
        Task<OrbShowingResult> text = Show(new OrbText("Hi", OrbFont.NotoSans), 3, OrbPriority.Normal);
        PlayUntil(() => Clip(_played[^1]) == OrbClip.Hold);
        _down = true;

        PlayFor(1);

        _played[^1].Pose.Degraded.Amber.Should().BeGreaterThan(0.9);
        Clip(_played[^1]).Should().Be(OrbClip.Hold, "the showing goes on, Degraded laid over it");
        _console.Output.Should().NotContain("kind=degraded");
        PlayFor(4);
        (await text).End.Should().Be(OrbShowingEnd.Shown, "Degraded never ends a showing");
    }

    [Fact]
    public async Task TheOrbNeverJumps_ThroughAGatherAChangeACutInAndARelease()
    {
        await Boot();
        int from = _played.Count;
        Task<OrbShowingResult> logo = Show(new OrbLogo(null), 0.5, OrbPriority.Normal);
        Task<OrbShowingResult> text = Show(new OrbText("Hi", OrbFont.NotoSans), 3, OrbPriority.Normal);
        PlayFor(2.5);
        Task<OrbShowingResult> flip = Show(new OrbLogoFlip(new OrbLogo("logo.json"), new OrbLogo(null)), 1.5, OrbPriority.Alert);
        PlayFor(6);
        (await logo).End.Should().Be(OrbShowingEnd.Shown);
        (await text).End.Should().Be(OrbShowingEnd.Interrupted, "the alert cut in");
        (await flip).End.Should().Be(OrbShowingEnd.Shown);

        Steps boot = Moves(_played.Take(from));
        Steps showings = Moves(After(from));
        _played.Should().Contain(played => played.Pose.Previous.HasValue, "the walk changed one figure into the next");
        showings.Farthest.Should().BeLessThanOrEqualTo(boot.Farthest * 1.25, "no point moves further in one frame than in the approved boot show, which forms and turns its own logo");
        showings.Morph.Should().BeLessThan(0.05);
        showings.Change.Should().BeLessThan(0.05);
    }

    [Fact]
    public void ABootLogoThatCannotBeShown_FallsBackToTheAaieMark_WithItsLine()
    {
        _layer.Settings(settings => settings.Override(BootSettings.Logo, "missing.json"));

        BootLogo.Set();

        _console.Output.Should().Contain("boot logo=refused reason=").And.Contain("missing.json");
        OrbShowing boot = ServiceLookup.Get<OrbStack>().TakeBoot();
        using OrbFigure figure = boot.Figure!;
        figure.Front.Should().BeSameAs(OrbFigureTests.AaieFront());
        figure.Back.Should().NotBeNull("the boot show is the logo to logo coin flip");
    }

    [Fact]
    public void ABootLogoSetInSettings_IsTheBootShowsFigure_FlippingIntoItself()
    {
        _layer.Settings(settings => settings.Override(BootSettings.Logo, "logo.json"));

        BootLogo.Set();

        OrbShowing boot = ServiceLookup.Get<OrbStack>().TakeBoot();
        using OrbFigure figure = boot.Figure!;
        boot.Request.Content.Should().Be(new OrbLogoFlip(new OrbLogo("logo.json"), new OrbLogo("logo.json")));
        figure.Coin!.Parts.Should().HaveCount((OrbFigureTests.AaieParts() * 2) - 1);
        _console.Output.Should().NotContain("boot logo=refused");
    }

    [Fact]
    public async Task TheBootShowsFlip_IsDisposedOnTheFirstFrameThatNoLongerShowsIt_NeverWhileItIsShown()
    {
        _ = Start();
        OrbFigure flip = _boot!.Figure!;
        flip.Back.Should().NotBeNull("the boot show is the logo to logo coin flip");

        PlayUntil(() => _stage!.Walking);
        await _boot.Ended;

        _played.Should().OnlyContain(played => played.Pose.Figure == flip, "the boot show shows its flip in every frame up to its end");
        OrbFigureTests.Released(flip).Should().BeFalse("its last frame still shows it");
        PlayFor(Frame);
        _played[^1].Pose.Figure.Should().BeNull("the idle orb is the floor");
        OrbFigureTests.Released(flip).Should().BeTrue("the stage disposes it on the first frame that no longer shows it");
    }

    [Fact]
    public async Task AShowingReplacedByTheNext_HasItsFigureDisposedOnlyOnceTheChangeIsDone_AndTheNextKeepsItsOwn()
    {
        Task<OrbShowingResult> first = Show(new OrbLogo(null), 0.5, OrbPriority.Normal);
        Task<OrbShowingResult> next = Show(new OrbLogo("logo.json"), 0.5, OrbPriority.Normal);
        await Boot();
        PlayUntil(() => _played[^1].Pose.Figure is { Coin: not null } shown && shown.Back is null);
        OrbFigure replaced = _played[^1].Pose.Figure!;

        // Frame by frame: while the pose shows the first figure, as the figure or as the one before it, it is not released.
        PlayUntil(() =>
        {
            OrbPose pose = _played[^1].Pose;
            bool shows = pose.Figure == replaced || (pose.Previous is { } before && before.Figure == replaced);
            OrbFigureTests.Released(replaced).Should().Be(!shows, "a figure is released exactly when no pose shows it");
            return !shows;
        });

        (await first).End.Should().Be(OrbShowingEnd.Shown);
        _played.Any(played => played.Pose.Previous is { } before && before.Figure == replaced).Should().BeTrue("the next was changed into straight from it");
        OrbFigure following = _played[^1].Pose.Figure!;
        following.Should().NotBeSameAs(replaced);
        OrbFigureTests.Released(following).Should().BeFalse("the showing on the orb keeps its figure");
        PlayFor(3);
        (await next).End.Should().Be(OrbShowingEnd.Shown);
        OrbFigureTests.Released(following).Should().BeTrue("released once its release has reached the ring");
    }

    [Fact]
    public async Task AtShutdown_TheStageDisposesTheFigureOnTheOrb_AndTheStackEveryFigureThatNeverLeftIt()
    {
        Task<OrbShowingResult> shown = Show(new OrbLogo(null), 30, OrbPriority.Normal);
        await Boot();
        PlayUntil(() => Clip(_played[^1]) == OrbClip.Hold);
        OrbFigure onTheOrb = _played[^1].Pose.Figure!;
        using var stack = new OrbStack();
        OrbFigure waiting = OrbFigures.Of(new OrbLogo("logo.json"));
        OrbFigure boot = OrbFigures.Of(BootLogo.Content(null, null));
        stack.Add(OrbShowing.Create(stack.Ask(), new OrbShowRequest(new OrbLogo("logo.json"), TimeSpan.FromSeconds(1), OrbPriority.Normal), waiting), CancellationToken.None);
        stack.Boot(boot, BootLogo.Content(null, null));

        _stage!.Dispose();
        stack.Dispose();

        OrbFigureTests.Released(onTheOrb).Should().BeTrue("the stage disposes what it still shows after its last frame");
        OrbFigureTests.Released(waiting).Should().BeTrue("a showing still waiting is the stack's");
        OrbFigureTests.Released(boot).Should().BeTrue("a boot showing set but never taken is the stack's");
        shown.IsCompleted.Should().BeFalse("nothing played it to its end: its caller hears back through its own stop, as a script step does (OrbActions.Show)");
    }

    [Fact]
    public async Task ACutInCancelledAsTheShowingItCutsBeginsToLeave_IsTakenFirst_SoTheFramesGoOn_AndItEndsCancelled()
    {
        await Boot();
        Task<OrbShowingResult> normal = Show(new OrbLogo("logo.json"), 10, OrbPriority.Normal);
        PlayUntil(() => Clip(_played[^1]) == OrbClip.Gather);
        using var cancel = new CancellationTokenSource();
        Task<OrbShowingResult> alert = Show(new OrbLogo(null), 1, OrbPriority.Alert, cancel.Token);

        // Its caller cancels the cut-in on the frames thread as the showing it cuts writes that it is leaving: before the
        // stage took the cut-in first, that came between seeing a higher priority waiting and taking it, and nothing was left to take.
        _onLine = line =>
        {
            if (line.Contains("priority=normal state=releasing", StringComparison.Ordinal))
            {
                cancel.Cancel();
            }
        };
        PlayFor(6);

        (await normal).End.Should().Be(OrbShowingEnd.Interrupted, "the cut-in was taken before it left");
        (await alert).End.Should().Be(OrbShowingEnd.Cancelled, "cancelled on the orb, it ends at its next shared keyframe");
        After(_played.Count - 30).Should().OnlyContain(played => Clip(played) == OrbClip.Idle, "the frames went on, back to the idle ring");
    }

    [Fact]
    public async Task AShowingACutInInterrupts_HasItsFigureDisposedOnceTheChangeIsDone_AndTheCutInKeepsItsOwn()
    {
        await Boot();
        Task<OrbShowingResult> normal = Show(new OrbLogo("logo.json"), 10, OrbPriority.Normal);
        PlayUntil(() => Clip(_played[^1]) == OrbClip.Hold);
        OrbFigure cut = _played[^1].Pose.Figure!;
        Task<OrbShowingResult> alert = Show(new OrbLogo(null), 1, OrbPriority.Alert);

        PlayUntil(() =>
        {
            OrbPose pose = _played[^1].Pose;
            bool shows = pose.Figure == cut || (pose.Previous is { } before && before.Figure == cut);
            OrbFigureTests.Released(cut).Should().Be(!shows, "a figure is released exactly when no pose shows it");
            return !shows;
        });

        (await normal).End.Should().Be(OrbShowingEnd.Interrupted);
        OrbFigure cutIn = _played[^1].Pose.Figure!;
        OrbFigureTests.Released(cutIn).Should().BeFalse("the showing on the orb keeps its figure");
        PlayFor(4);
        (await alert).End.Should().Be(OrbShowingEnd.Shown);
        OrbFigureTests.Released(cutIn).Should().BeTrue("released once its release has reached the ring");
    }

    [Fact]
    public async Task AShowingCancelledWhileShown_HasItsFigureDisposedOnceItsReleaseHasReachedTheRing()
    {
        using var cancel = new CancellationTokenSource();
        await Boot();
        Task<OrbShowingResult> shown = Show(new OrbLogo("logo.json"), 30, OrbPriority.Normal, cancel.Token);
        PlayUntil(() => Clip(_played[^1]) == OrbClip.Hold);
        OrbFigure figure = _played[^1].Pose.Figure!;

        await cancel.CancelAsync();
        PlayUntil(() => _played[^1].Pose.Figure == null);

        (await shown).End.Should().Be(OrbShowingEnd.Cancelled);
        _played.Where(played => Clip(played) == OrbClip.Release).Should().OnlyContain(played => played.Pose.Figure == figure, "it releases from its figure");
        OrbFigureTests.Released(figure).Should().BeTrue("the first frame that no longer shows it disposes it");
    }

    [Fact]
    public async Task AtTheJittersHandOff_TheBootShowsFigureIsDisposedOnTheHandOffFrame_NeverBefore()
    {
        Task<OrbShowingResult> waiting = Show(new OrbLogo("logo.json"), 1, OrbPriority.Normal);
        _ = Start();
        OrbFigure boot = _boot!.Figure!;

        PlayUntil(() =>
        {
            bool handed = Clip(_played[^1]) == OrbClip.JitterToFigure;
            OrbFigureTests.Released(boot).Should().Be(handed, "the boot show's figure is shown up to the hand-off and released on its frame");
            return handed;
        });

        _played[^1].Pose.Figure.Should().NotBe(boot);
        _played[^1].Pose.Previous.Should().BeNull("the jitter turns straight into the showing, the boot figure no longer shown");
        PlayFor(4);
        (await waiting).End.Should().Be(OrbShowingEnd.Shown);
    }

    [Fact]
    public void ABootShowingReplaced_HasItsFigureDisposed_AndTheNewOneIsTheStacksUntilTaken()
    {
        using var stack = new OrbStack();
        OrbFigure first = OrbFigures.Of(BootLogo.Content(null, null));
        OrbFigure second = OrbFigures.Of(BootLogo.Content("logo.json", null));

        stack.Boot(first, BootLogo.Content(null, null));
        stack.Boot(second, BootLogo.Content("logo.json", null));

        OrbFigureTests.Released(first).Should().BeTrue("the stack owned it, and nothing will take it now");
        OrbFigureTests.Released(second).Should().BeFalse();
        OrbShowing taken = stack.TakeBoot();
        using OrbFigure kept = taken.Figure!;
        kept.Should().BeSameAs(second);
    }

    [Fact]
    public async Task AShowingAddedOnceTheStackIsDisposed_HasItsFigureDisposedAtOnce_AndEndsCancelled()
    {
        var stack = new OrbStack();
        stack.Dispose();
        OrbFigure figure = OrbFigures.Of(new OrbLogo(null));
        OrbShowing showing = OrbShowing.Create(stack.Ask(), new OrbShowRequest(new OrbLogo(null), TimeSpan.FromSeconds(1), OrbPriority.Normal), figure);

        stack.Add(showing, CancellationToken.None);

        OrbFigureTests.Released(figure).Should().BeTrue("nothing will play it once the run has shut down");
        showing.Ended.IsCompleted.Should().BeTrue("its caller hears back at once, not at its own stop");
        (await showing.Ended).Should().Be(new OrbShowingResult(OrbShowingEnd.Cancelled, TimeSpan.Zero, "asked once the orb had shut down"));
        stack.Take().Should().BeNull();
    }

    [Fact]
    public void AFigureWhoseHandOverFails_IsDisposedAsItFails()
    {
        // Each is also the test's own, so it is released even should the hand-over not release it.
        using OrbFigure toShowing = OrbFigure.CreateAaie();
        try
        {
            _ = OrbShowing.Create(1, null!, toShowing);
        }
        catch (ArgumentNullException)
        {
            OrbFigureTests.Released(toShowing).Should().BeTrue("no showing holds it");
        }

        using var stack = new OrbStack();
        using OrbFigure toBoot = OrbFigure.CreateAaie();
        try
        {
            stack.Boot(toBoot, null!);
        }
        catch (ArgumentNullException)
        {
            OrbFigureTests.Released(toBoot).Should().BeTrue("it never went on the stack");
        }

        OrbFigure toStage = OrbFigure.CreateAaie();
        OrbShowing boot = OrbShowing.Create(2, new OrbShowRequest(BootLogo.Content(null, null), TimeSpan.Zero, OrbPriority.Boot), toStage);
        try
        {
            using OrbStage never = OrbStage.Create(null!, boot);
        }
        catch (ArgumentNullException)
        {
            OrbFigureTests.Released(toStage).Should().BeTrue("no stage was made to own it");
        }

        _console.Output.Should().NotContain("state=forming", "the stage refused before the boot showing formed");
        OrbFigureTests.Released(toShowing).Should().BeTrue("each hand-over above failed, and released its figure as it did");
        OrbFigureTests.Released(toBoot).Should().BeTrue();
        OrbFigureTests.Released(toStage).Should().BeTrue();
    }

    [Fact]
    public void DisposingTheDesktopsRegisteredServices_DisposesItsOrbStack_AndEveryFigureStillOnIt()
    {
        OrbFigure boot = OrbFigures.Of(BootLogo.Content(null, null));
        OrbFigure waiting = OrbFigures.Of(new OrbLogo(null));
        TestLayer desktop = TestLookup.Begin(Unfaked.Production).Register(Denice.Desktop.Registration.Register);
        try
        {
            OrbStack stack = ServiceLookup.Get<OrbStack>();
            stack.Boot(boot, BootLogo.Content(null, null));
            stack.Add(OrbShowing.Create(stack.Ask(), new OrbShowRequest(new OrbLogo(null), TimeSpan.FromSeconds(1), OrbPriority.Normal), waiting), CancellationToken.None);
        }
        finally
        {
            desktop.Dispose();
        }

        OrbFigureTests.Released(boot).Should().BeTrue("the lookup disposes the registered stack at shutdown, and the stack its boot showing's figure");
        OrbFigureTests.Released(waiting).Should().BeTrue("and every showing's figure still waiting");
    }

    [Fact]
    public async Task AWaitingShowingCancelled_HasItsFigureDisposedAsItLeavesTheStack()
    {
        using var cancel = new CancellationTokenSource();
        using var stack = new OrbStack();
        OrbFigure figure = OrbFigures.Of(new OrbLogo(null));
        OrbShowing showing = OrbShowing.Create(stack.Ask(), new OrbShowRequest(new OrbLogo(null), TimeSpan.FromSeconds(1), OrbPriority.Normal), figure);
        stack.Add(showing, cancel.Token);

        await cancel.CancelAsync();

        (await showing.Ended).Should().Be(new OrbShowingResult(OrbShowingEnd.Cancelled, TimeSpan.Zero, "cancelled while it waited"));
        OrbFigureTests.Released(figure).Should().BeTrue("never taken, never drawn: the stack releases it as it leaves");
        stack.Take().Should().BeNull();
    }

    // The most any core point, the morph and a change under way move from one frame to the next, the body placed as the scene
    // places it. A change starts with the figure before and nothing changed, so its start is no step.
    private static Steps Moves(IEnumerable<Played> frames)
    {
        OrbBody body = OrbBody.Create(OrbParticles.Create(), OrbMotion.Stored);
        using OrbFigure aaie = OrbFigure.CreateAaie();
        double[] last = [];
        var most = new Steps(0, 0, 0);
        Played? before = null;
        foreach (Played played in frames)
        {
            OrbPose pose = played.Pose;
            body.Move(pose);
            body.Place(pose.Look.Morph, Matrix4x4.Identity, new FigurePlace(pose.Figure ?? aaie, pose.CoinTurns, pose.Sway), pose.Previous, pose.Change);
            double[] now = body.Core.ToArray();
            if (before is not null)
            {
                most = new Steps(
                    Math.Max(most.Farthest, now.Zip(last, (a, b) => Math.Abs(a - b)).Max()),
                    Math.Max(most.Morph, Math.Abs(pose.Look.Morph - before.Pose.Look.Morph)),
                    pose.Previous.HasValue && before.Pose.Previous.HasValue ? Math.Max(most.Change, Math.Abs(pose.Change - before.Pose.Change)) : most.Change);
            }

            last = now;
            before = played;
        }

        return most;
    }

    private static OrbClip Clip(Played played) => Graph.Edges[played.Pose.Edge].Clip;

    private static Task<OrbShowingResult> Show(OrbContent content, double seconds, OrbPriority priority, CancellationToken cancel = default) =>
        ServiceLookup.Get<IOrbDisplay>().ShowAsync(new OrbShowRequest(content, TimeSpan.FromSeconds(seconds), priority), cancel);

    // The boot show from its first frame, ready at once, played until it has finished and the stage walks on its own.
    private Task<OrbShowingResult> Boot()
    {
        _ = Start();
        PlayUntil(() => _stage!.Walking);
        return _boot!.Ended;
    }

    // The boot show before its first frame, ready at once, and the stage over it.
    private BootShow Start()
    {
        BootShow show = BootShow.Create();
        show.Ready(0.3, static () => true);
        _boot = ServiceLookup.Get<OrbStack>().TakeBoot();
        _stage = OrbStage.Create(show, _boot);
        return show;
    }

    private void PlayFor(double seconds)
    {
        double end = Now + seconds;
        PlayUntil(() => Now >= end);
    }

    private void PlayUntil(Func<bool> done)
    {
        OrbStage stage = _stage ?? throw new InvalidOperationException("The boot show has not started.");
        for (int frames = 0; frames < 60 * 60; frames++)
        {
            _played.Add(new Played(Now, stage.Advance(Now, _down, ServiceLookup.Get<OrbStack>())));
            _frame++;
            if (done())
            {
                return;
            }
        }

        throw new InvalidOperationException("The orb never got there within a minute.");
    }

    private IEnumerable<Played> After(int from) => _played.Skip(Math.Max(0, from));

    // Each run-output line of the showings matching a part, its showing's number and time left out.
    private string[] Lines(string showing) =>
    [
        .. _console.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(line => line.Contains(showing, StringComparison.Ordinal))
            .Select(line => string.Join(' ', line.Split(' ').Skip(2).SkipLast(1))),
    ];

    private sealed record Played(double Seconds, OrbPose Pose);

    /// <summary>The test's console, each line it writes also handed to the test's hook, when it has set one, as it is written.</summary>
    private sealed class HookedConsole(IConsole console, Func<Action<string>?> hook) : IConsole
    {
        public void Write(string text) => console.Write(text);

        public void WriteLine(string text)
        {
            console.WriteLine(text);
            hook()?.Invoke(text);
        }

        public void ErrorWrite(string text) => console.ErrorWrite(text);

        public void ErrorWriteLine(string text) => console.ErrorWriteLine(text);

        public Task<string> ReadToEndAsync(CancellationToken ct) => console.ReadToEndAsync(ct);
    }

    private sealed record Steps(double Farthest, double Morph, double Change);
}
