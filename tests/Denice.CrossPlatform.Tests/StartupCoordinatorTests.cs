// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Desktop.Audio;
using Denice.Desktop.Startup;
using Denice.TestHelpers;
using FluentAssertions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The start's one owner of the transition to online (#335): the plan is
/// the registered steps, evidence binds to one attempt and dies with a loss, only the owner's armed boundary commits, once,
/// atomically, and one fully formed event is published.
/// </summary>
public sealed class StartupCoordinatorTests : IDisposable
{
    private const long Boundary = 1_000;
    private static readonly Guid Run = new("00000000-0000-0000-0000-000000000335");

    // The coordinator reads its plan and each attempt's steps from the lookup, so every test runs in a layer of its own that
    // registers exactly its steps, with nothing of production's.
    private readonly TestLayer _layer = TestLookup.Begin(Unfaked.Fail);

    /// <inheritdoc />
    public void Dispose() => _layer.Dispose();

    [Fact]
    public void AnEmptyPlanOrOneRegisteringAStepTwice_IsRefused()
    {
        var page = new Step("page");
        FluentActions.Invoking(() => PlanOf()).Should().Throw<InvalidOperationException>("an empty plan would have nothing to prove");
        FluentActions.Invoking(() => PlanOf(page, new Step("page"))).Should().Throw<InvalidOperationException>().WithMessage("*'page' twice*");
        FluentActions.Invoking(() => PlanOf(page, new Step(" "))).Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void ARegisteredStepThatNeverReportsEvidence_BlocksTheTransitionAndIsNamed()
    {
        Step[] steps = Steps();
        var speech = new Step("speech");
        IStartupStep[] plan = [.. steps, speech];
        StartupCoordinator coordinator = Registered(plan);
        _ = coordinator.BeginAttempt(CancellationToken.None);
        foreach (Step step in steps)
        {
            step.Evidence!.ReportReady();
        }

        StartupCoordinator.Boundary boundary = coordinator.ArmBoundary(Boundary, OnScreenAnimation.Drawn);

        boundary.TryCommit(Boundary, Boundary + 1).Should().BeFalse("registering a step makes its result required, with no default success");
        coordinator.WaitingFor.Should().Be("speech", "the missing evidence names the step that did not supply it");
        speech.Started.Should().Be(1, "every registered step is started by the coordinator itself");
    }

    [Fact]
    public void AFinalAnimationBehindTheDecision_WithTheLogoTurnShown_CommitsIt_AndReportsHowFarBehind()
    {
        // The approved gate is the logo turn complete; how far the latest frame is behind is measured and reported only.
        StartupCoordinator coordinator = ProvenAttempt(Steps());
        var behind = new OnScreenAnimation { Behind = OnScreenAnimation.TwoSlots + 1 };
        StartupCoordinator.Boundary boundary = coordinator.ArmBoundary(Boundary, behind);

        boundary.TryCommit(Boundary, Boundary + 1).Should().BeTrue();

        coordinator.IsCommitted.Should().BeTrue();
        boundary.AnimationRefused.Should().BeFalse();
        boundary.AnimationBehindNanoseconds.Should().Be(OnScreenAnimation.TwoSlots + 1);
    }

    [Fact]
    public void FreshFramesThatNeverShowedTheCoinsTurnFinished_RefuseTheBoundary()
    {
        StartupCoordinator coordinator = ProvenAttempt(Steps());
        var unfinished = new OnScreenAnimation { Turned = false };
        StartupCoordinator.Boundary boundary = coordinator.ArmBoundary(Boundary, unfinished);

        boundary.TryCommit(Boundary, Boundary + 1).Should().BeFalse("frames on screen at the decision prove drawing, not that the final step was drawn");

        boundary.AnimationRefused.Should().BeTrue();
        boundary.AnimationTurnShown.Should().BeFalse();
        coordinator.IsCommitted.Should().BeFalse();
    }

    [Fact]
    public void ATurnLateAtTheScheduledCycle_HoldsTheBoundaryUndecided_AndTheFirstCycleAfterItIsShownCommitsOnce_AtThatCyclesFirstFrame()
    {
        // The scheduled cycle comes in time with every result proven but the coin's turn not yet on screen: the boundary
        // waits, undecided, past the 200 ms cutoff that is only for a missing cycle, and the first cycle after the turn is
        // shown commits it, its release that cycle's first frame and its transition the clock at that decision.
        var clock = new FakeTimeProvider(DateTimeOffset.MinValue);
        _ = _layer.Use<TimeProvider>(clock);
        StartupCoordinator coordinator = ProvenAttempt(Steps());
        var late = new OnScreenAnimation { Turned = false };
        StartupCoordinator.Boundary boundary = coordinator.ArmBoundary(Boundary, late, (Boundary / 100) + 1_000, (Boundary / 100) + 100_000);

        boundary.TryCommit(Boundary, Boundary + 10).Should().BeFalse();
        boundary.WaitingForTurn.Should().BeTrue("only the turn was lacking, so the decision waits for it");
        boundary.IsCommitted.Should().BeFalse();
        boundary.IsRefused.Should().BeFalse();
        boundary.TryCommit(Boundary + 10, Boundary + 20).Should().BeFalse("the turn is still not on screen, so the next cycle waits on");
        clock.Advance(TimeSpan.FromTicks(5_000));
        late.Turned = true;

        boundary.TryCommit(Boundary + 20, Boundary + 30).Should().BeTrue();
        boundary.TryCommit(Boundary + 30, Boundary + 40).Should().BeFalse("a boundary commits once");
        coordinator.IsCommitted.Should().BeTrue();
        boundary.CommittedLate.Should().BeTrue();
        boundary.WaitingForTurn.Should().BeFalse();
        boundary.AnimationTurnShown.Should().BeTrue();
        boundary.AtNanoseconds.Should().Be(Boundary, "the boundary keeps its scheduled sample");
        boundary.ReleaseNanoseconds.Should().Be(Boundary + 20, "the hit is released at the first frame of the cycle that committed it");
        boundary.TransitionNanoseconds.Should().Be(500_000, "the transition is the clock at the late decision, never backdated");
        boundary.WaitedForTurn.Should().BeTrue("the scheduled cycle held the hit for the turn");
        boundary.WaitContinuous.Should().BeTrue("each cycle of the wait began where the one before it ended");
        boundary.WaitedThroughNanoseconds.Should().Be(Boundary + 20, "the last cycle that found the turn lacking ended where the release began");
    }

    // The wait's proof is the coordinator's own: one cycle that starts anywhere but where the last waiting cycle ended, a gap
    // or an overlap, inside the wait or at the release, breaks it, and the commit itself is unchanged.
    [Theory]
    [InlineData(11, 21, 21)]
    [InlineData(9, 19, 19)]
    [InlineData(10, 20, 31)]
    [InlineData(10, 20, 19)]
    public void AWaitWithAnyCycleNotBeginningWhereTheLastEnded_CommitsAsBefore_ButIsNotProvenContinuous(long second, long secondEnd, long release)
    {
        var clock = new FakeTimeProvider(DateTimeOffset.MinValue);
        _ = _layer.Use<TimeProvider>(clock);
        StartupCoordinator coordinator = ProvenAttempt(Steps());
        var late = new OnScreenAnimation { Turned = false };
        StartupCoordinator.Boundary boundary = coordinator.ArmBoundary(Boundary, late, (Boundary / 100) + 1_000, (Boundary / 100) + 100_000);
        boundary.TryCommit(Boundary, Boundary + 10).Should().BeFalse("only the turn is lacking, so the scheduled cycle waits");
        boundary.TryCommit(Boundary + second, Boundary + secondEnd).Should().BeFalse("the turn is still not on screen");
        late.Turned = true;

        boundary.TryCommit(Boundary + release, Boundary + release + 10).Should().BeTrue("the proof is evidence only: the commit is decided as before");

        boundary.ReleaseNanoseconds.Should().Be(Boundary + release, "the hit is released at the committing cycle's first frame, as before");
        boundary.WaitedForTurn.Should().BeTrue("the scheduled cycle held the hit for the turn");
        boundary.WaitContinuous.Should().BeFalse("a gap or an overlap anywhere in the wait leaves it unproven");
    }

    [Fact]
    public void ABoundaryThatNeverWaited_NamesNoWait()
    {
        StartupCoordinator coordinator = ProvenAttempt(Steps());
        StartupCoordinator.Boundary boundary = coordinator.ArmBoundary(Boundary, new OnScreenAnimation());

        boundary.TryCommit(Boundary, Boundary + 1).Should().BeTrue("every result is proven and the turn is on screen");

        boundary.WaitedForTurn.Should().BeFalse("the scheduled cycle committed at once");
        boundary.WaitContinuous.Should().BeFalse("there was no wait to prove");
        boundary.WaitedThroughNanoseconds.Should().Be(long.MinValue, "no cycle waited for the turn");
    }

    [Fact]
    public void ATurnThatNeverComesByItsLimit_RefusesTheWaitingBoundary_ForTheFinalAnimation()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.MinValue);
        _ = _layer.Use<TimeProvider>(clock);
        StartupCoordinator coordinator = ProvenAttempt(Steps());
        var frozen = new OnScreenAnimation { Turned = false };
        StartupCoordinator.Boundary boundary = coordinator.ArmBoundary(Boundary, frozen, (Boundary / 100) + 1_000, 2_000);
        boundary.TryCommit(Boundary, Boundary + 10).Should().BeFalse();
        boundary.WaitingForTurn.Should().BeTrue();
        clock.Advance(TimeSpan.FromTicks(2_000));

        boundary.TryCommit(Boundary + 10, Boundary + 20).Should().BeFalse("the turn limit passed with the turn still not shown");

        boundary.IsRefused.Should().BeTrue();
        boundary.AnimationRefused.Should().BeTrue("every other result was proven: the turn is what never came");
        boundary.AnimationTurnShown.Should().BeFalse();
        boundary.WaitingForTurn.Should().BeFalse();
        coordinator.IsCommitted.Should().BeFalse();
    }

    [Fact]
    public void AResultLostWhileTheTurnIsLate_RefusesTheWaitingBoundary_AndTheTurnArrivingAfterwardsCannotCommit()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.MinValue);
        _ = _layer.Use<TimeProvider>(clock);
        Step[] steps = Steps();
        StartupCoordinator coordinator = ProvenAttempt(steps);
        var late = new OnScreenAnimation { Turned = false };
        StartupCoordinator.Boundary boundary = coordinator.ArmBoundary(Boundary, late, (Boundary / 100) + 1_000, (Boundary / 100) + 100_000);
        boundary.TryCommit(Boundary, Boundary + 10).Should().BeFalse();
        steps[0].Evidence!.ReportLost("the graphics process ended");
        late.Turned = true;

        boundary.TryCommit(Boundary + 10, Boundary + 20).Should().BeFalse("a mandatory loss cannot commit");
        boundary.TryCommit(Boundary + 20, Boundary + 30).Should().BeFalse();

        boundary.IsRefused.Should().BeTrue();
        boundary.AnimationRefused.Should().BeFalse("the loss refused it, not the animation");
        coordinator.IsCommitted.Should().BeFalse();
    }

    [Fact]
    public void AScheduledCycleMissedOrAnArmingWithNoTurnLimit_StillRefusesALateTurnAtOnce()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.MinValue);
        _ = _layer.Use<TimeProvider>(clock);
        StartupCoordinator coordinator = ProvenAttempt(Steps());
        var late = new OnScreenAnimation { Turned = false };
        StartupCoordinator.Boundary missed = coordinator.ArmBoundary(Boundary, late, (Boundary / 100) + 1_000, (Boundary / 100) + 100_000);

        missed.TryCommit(Boundary + 1, Boundary + 10).Should().BeFalse();
        missed.Missed.Should().BeTrue("no cycle held the scheduled sample");
        missed.WaitingForTurn.Should().BeFalse();
        StartupCoordinator.Boundary unlimited = coordinator.ArmBoundary(Boundary + 100, late, (Boundary / 100) + 1_000);
        unlimited.TryCommit(Boundary + 100, Boundary + 110).Should().BeFalse();
        unlimited.AnimationRefused.Should().BeTrue("with a commit limit but no turn limit the decision refuses at once, as before");
        unlimited.WaitingForTurn.Should().BeFalse();
    }

    [Fact]
    public void TheDeadlinesDegradedBoundary_NeverWaitsForALateTurn_AndRefusesAtOnce()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.MinValue);
        _ = _layer.Use<TimeProvider>(clock);
        Step[] steps = Steps();
        StartupCoordinator coordinator = PermittingBrowserAudio(steps);
        _ = coordinator.BeginAttempt(CancellationToken.None);
        ProveAllBut(steps, "browser audio");
        StartupCoordinator.Boundary deadline = coordinator.ArmDegradedBoundary(Boundary, new OnScreenAnimation { Turned = false }, (Boundary / 100) + 1_000);

        deadline.TryCommit(Boundary, Boundary + 10).Should().BeFalse();

        deadline.TurnBefore.Should().Be(long.MaxValue, "a degraded boundary has no turn limit");
        deadline.WaitingForTurn.Should().BeFalse("the deadline's boundary never waits");
        deadline.AnimationRefused.Should().BeTrue();
        coordinator.IsCommitted.Should().BeFalse();
    }

    [Fact]
    public void AHitWaitingForALateTurn_PlaysNothingWhileItWaits_AndTheWholeHitOnce_FromTheCycleThatCommitsIt()
    {
        const int Cycle = 480;
        const long Start = 9_600;
        var clock = new FakeTimeProvider(DateTimeOffset.MinValue);
        _ = _layer.Use<TimeProvider>(clock);
        StartupCoordinator coordinator = ProvenAttempt(Steps());
        var late = new OnScreenAnimation { Turned = false };
        StartupCoordinator.Boundary boundary = coordinator.ArmBoundary(MixerClock.Nanoseconds(Start), late, long.MaxValue, 100_000_000);
        var cue = new CueHit(MixerWarmUpTests.Hit, Start, boundary);
        var mixed = new List<float>();
        long frame = Start - Cycle;
        for (; frame < Start + (2 * Cycle); frame += Cycle)
        {
            mixed.AddRange(MixCycle(cue, frame, Cycle));
        }

        mixed.Should().OnlyContain(static sample => sample == 0f, "nothing plays before the hit's frame or while the turn is late");
        boundary.WaitingForTurn.Should().BeTrue();
        cue.State.Should().Be(CueHit.HitState.Armed);
        late.Turned = true;
        mixed.Clear();
        long released = frame;
        long end = released + MixerWarmUpTests.Hit.Frames + Cycle;
        for (; frame < end; frame += Cycle)
        {
            mixed.AddRange(MixCycle(cue, frame, Cycle));
        }

        cue.Done.Should().BeTrue("the hit is mixed to its last frame within its own length after the committing cycle");
        cue.State.Should().Be(CueHit.HitState.Released);
        boundary.ReleaseNanoseconds.Should().Be(MixerClock.Nanoseconds(released));
        mixed.Take(MixerWarmUpTests.Hit.Frames).Should().Equal(MixerWarmUpTests.Hit.Left.ToArray(), "the whole hit plays once from the committing cycle's first frame");
        mixed.Skip(MixerWarmUpTests.Hit.Frames).Should().OnlyContain(static sample => sample == 0f, "and only once");
    }

    [Fact]
    public void AFinalAnimationAtMostTwoSlotsBehindTheDecision_CommitsIt_AndKeepsWhatItSaw()
    {
        StartupCoordinator coordinator = ProvenAttempt(Steps());
        var drawn = new OnScreenAnimation { Behind = OnScreenAnimation.TwoSlots };
        StartupCoordinator.Boundary boundary = coordinator.ArmBoundary(Boundary, drawn);

        boundary.TryCommit(Boundary, Boundary + 1).Should().BeTrue();
        drawn.Behind = long.MaxValue;

        boundary.AnimationRefused.Should().BeFalse();
        boundary.AnimationBehindNanoseconds.Should().Be(OnScreenAnimation.TwoSlots, "the decision keeps what it saw");
        boundary.AnimationLongestGapNanoseconds.Should().Be(OnScreenAnimation.TwoSlots);
    }

    [Fact]
    public void AStepsEvidence_IsHandedOutOnlyByTheCoordinatorOfItsAttempt()
    {
        Step[] steps = Steps();
        StartupCoordinator coordinator = Registered(steps);
        coordinator.EvidenceOf("browser audio").Should().BeNull("no attempt has begun");

        _ = coordinator.BeginAttempt(CancellationToken.None);

        coordinator.EvidenceOf("browser audio").Should().BeSameAs(steps[3].Evidence, "the attempt's own handle, which the start's owner alone holds the coordinator of");
        Action unknown = () => _ = coordinator.EvidenceOf("speech");
        unknown.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void ReturningFromItsStart_DoesNotMarkAStepReady_AndAStepThatThrowsKeepsTheStartClosed()
    {
        var quiet = new Step("graphics");
        var failing = new Step("server") { Failure = new IOException("the server did not start") };
        IStartupStep[] plan = [quiet, failing];
        StartupCoordinator coordinator = Registered(plan);

        _ = coordinator.BeginAttempt(CancellationToken.None);
        quiet.Evidence!.ReportReady();
        failing.Evidence!.ReportReady();

        coordinator.ArmBoundary(Boundary, OnScreenAnimation.Drawn).TryCommit(Boundary, Boundary + 1).Should().BeFalse("the step's own failure revoked its evidence");
        coordinator.WaitingFor.Should().Be("server (failed: the server did not start)");
    }

    [Fact]
    public void AStepWhoseStartThrowsBeforeReturningATask_IsNamed_LosesTheAttempt_AndItsLaterReportCannotCommit()
    {
        var throwing = new Step("server") { Thrown = new IOException("the server did not start") };
        var quiet = new Step("graphics");
        IStartupStep[] plan = [throwing, quiet];
        StartupCoordinator coordinator = Registered(plan);

        _ = coordinator.BeginAttempt(CancellationToken.None);
        quiet.Started.Should().Be(1, "a step that throws does not stop the steps after it from starting");
        coordinator.IsLost.Should().BeTrue("the throw is the step's failure for this attempt");
        quiet.Evidence!.ReportReady();
        throwing.Evidence!.ReportReady();

        coordinator.ArmBoundary(Boundary, OnScreenAnimation.Drawn).TryCommit(Boundary, Boundary + 1).Should().BeFalse("the step's failure revoked its evidence, and its later report cannot prove it again");
        coordinator.WaitingFor.Should().Be("server (failed: the server did not start)");
    }

    [Fact]
    public void TheTransitionCommitsOnlyAtTheArmedBoundaryOnceEveryResultOfItsAttemptIsProven()
    {
        Step[] steps = Steps();
        StartupCoordinator coordinator = Registered(steps);
        _ = coordinator.BeginAttempt(CancellationToken.None);
        coordinator.WaitingFor.Should().Be("graphics");

        foreach (Step step in steps.Where(step => !string.Equals(step.Name, "browser audio", StringComparison.Ordinal)))
        {
            step.Evidence!.ReportReady();
        }

        StartupCoordinator.Boundary boundary = coordinator.ArmBoundary(Boundary, OnScreenAnimation.Drawn);
        boundary.TryCommit(Boundary - 100, Boundary).Should().BeFalse("a cycle before the boundary's moment decides nothing");
        boundary.Decided.Should().BeFalse();
        boundary.TryCommit(Boundary, Boundary + 1).Should().BeFalse("browser audio has not arrived, so the THUMP stays withheld");
        coordinator.WaitingFor.Should().Be("browser audio");

        steps.Single(step => string.Equals(step.Name, "browser audio", StringComparison.Ordinal)).Evidence!.ReportReady();

        boundary.TryCommit(Boundary + 100, Boundary + 101).Should().BeFalse("the withheld boundary expired at its moment and never succeeds later");
        coordinator.ArmBoundary(Boundary + 500, OnScreenAnimation.Drawn).TryCommit(Boundary + 500, Boundary + 501).Should().BeTrue("only a newly planned boundary can release it");
        coordinator.IsCommitted.Should().BeTrue();
        coordinator.WaitingFor.Should().BeNull();
    }

    [Fact]
    public void OnlyTheOneCallThatCommits_IsToldItCommitted_SoTheHitCanNeverBeReplayed()
    {
        Step[] steps = Steps();
        StartupCoordinator coordinator = ProvenAttempt(steps);
        StartupCoordinator.Boundary boundary = coordinator.ArmBoundary(Boundary, OnScreenAnimation.Drawn);

        boundary.TryCommit(Boundary, Boundary + 1).Should().BeTrue();
        boundary.TryCommit(Boundary, Boundary + 1).Should().BeFalse("a repeated call is not a second winner");
    }

    [Fact]
    public void ABoundaryFromAnEarlierAttemptOrAReplacedBoundary_CannotCommit()
    {
        Step[] steps = Steps();
        StartupCoordinator coordinator = ProvenAttempt(steps);
        StartupCoordinator.Boundary first = coordinator.ArmBoundary(Boundary, OnScreenAnimation.Drawn);
        StartupCoordinator.Boundary second = coordinator.ArmBoundary(Boundary + 10, OnScreenAnimation.Drawn);
        first.TryCommit(Boundary, Boundary + 1).Should().BeFalse("the owner replaced that boundary");

        _ = coordinator.BeginAttempt(CancellationToken.None);
        foreach (Step step in steps)
        {
            step.Evidence!.ReportReady();
        }

        second.TryCommit(Boundary + 10, Boundary + 10 + 1).Should().BeFalse("a stale mixer callback from the earlier attempt cannot commit a later one");
        coordinator.ArmBoundary(Boundary + 20, OnScreenAnimation.Drawn).TryCommit(Boundary + 20, Boundary + 20 + 1).Should().BeTrue();
    }

    [Fact]
    public void AReportFromAnEarlierAttempt_NeverCountsForTheCurrentOne()
    {
        Step[] steps = Steps();
        StartupCoordinator coordinator = ProvenAttempt(steps);
        IStartupEvidence[] earlier = Array.ConvertAll(steps, step => step.Evidence!);

        // The page or graphics process restarted: a new attempt invalidates every dependent result.
        coordinator.BeginAttempt(CancellationToken.None).Should().Be(2);
        foreach (IStartupEvidence old in earlier)
        {
            old.ReportReady();
        }

        coordinator.ArmBoundary(Boundary, OnScreenAnimation.Drawn).TryCommit(Boundary, Boundary + 1).Should().BeFalse("a delayed callback from the old instance cannot reopen the gate");
        coordinator.WaitingFor.Should().Be("graphics");
    }

    [Fact]
    public void ALossWithholdsTheTransition_IsNamed_AndTheLostHandleNeverCountsAgain()
    {
        Step[] steps = Steps();
        StartupCoordinator coordinator = ProvenAttempt(steps);
        IStartupEvidence page = steps.Single(step => string.Equals(step.Name, "page", StringComparison.Ordinal)).Evidence!;
        StartupCoordinator.Boundary boundary = coordinator.ArmBoundary(Boundary, OnScreenAnimation.Drawn);

        page.ReportLost("its renderer ended");
        coordinator.WaitingFor.Should().Be("page (its renderer ended)");

        page.ReportReady();
        boundary.TryCommit(Boundary, Boundary + 1).Should().BeFalse("a stale callback after a loss cannot prove the step again, even within the attempt");
        coordinator.WaitingFor.Should().Be("page (its renderer ended)");
    }

    [Fact]
    public void ALaterLossCannotRewriteTheCommittedTransition_AndNoFurtherAttemptOrBoundaryBegins()
    {
        Step[] steps = Steps();
        StartupCoordinator coordinator = ProvenAttempt(steps);
        coordinator.ArmBoundary(Boundary, OnScreenAnimation.Drawn).TryCommit(Boundary, Boundary + 1).Should().BeTrue();

        steps[0].Evidence!.ReportLost("the graphics process ended");

        coordinator.IsCommitted.Should().BeTrue("a later failure changes live health, never the startup event");
        FluentActions.Invoking(() => coordinator.BeginAttempt(CancellationToken.None)).Should().Throw<InvalidOperationException>("there is never a second THUMP");
        FluentActions.Invoking(() => coordinator.ArmBoundary(Boundary + 5, OnScreenAnimation.Drawn)).Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public async Task TheEventIsPublishedOnlyAfterTheCommit_FullyFormed_AndEveryObserverReceivesTheSameOne()
    {
        Step[] steps = Steps();
        StartupCoordinator coordinator = ProvenAttempt(steps);
        Task<OnlineEvent> early = coordinator.WhenOnline;
        StartupCoordinator.Boundary boundary = coordinator.ArmBoundary(Boundary, OnScreenAnimation.Drawn);
        coordinator.Publish().Should().BeFalse("nothing is committed");

        // Publication may run at any moment after the commit's one atomic change: the event's moment is the boundary's own,
        // fixed before the commit, so no interleaving can publish a moment of zero.
        boundary.TryCommit(Boundary - 3, Boundary + 7).Should().BeTrue();
        early.IsCompleted.Should().BeFalse("the audio thread's commit publishes nothing itself");
        coordinator.Publish().Should().BeTrue();

        OnlineEvent online = await early;
        online.Run.Should().Be(Run, "the event names the run whose start it is");
        online.Attempt.Should().Be(1);
        online.AtNanoseconds.Should().Be(Boundary);
        online.Steps.Should().Equal(steps.Select(step => step.Name), "the event names the registered steps whose evidence it used");
        online.Evidence.Should().Equal(steps.Select(step => step.Name + "'s evidence"), "and each one's evidence, in the same order");
        coordinator.Publish().Should().BeTrue();
        (await coordinator.WhenOnline).Should().Be(online, "a late observer receives the same event");
    }

    [Theory]
    [InlineData(-5, Boundary)]
    [InlineData(0, Boundary)]
    [InlineData(7, Boundary + 700)]
    public void TheTransitionIsTheLaterOfTheScheduledSampleAndTheClockAtTheDecision_WhileTheBoundaryKeepsItsScheduledSample(int ticksAfterTheSample, long transition)
    {
        // A clock whose 100 ns ticks count from nanosecond zero, the synthesized cycle's own time: the cycle that holds the
        // boundary is decided 500 ns before its sample (rendered ahead), at it, or 700 ns after it (an output whose sample
        // clock paused, its cycle rendered late on its original frames).
        var clock = new FakeTimeProvider(DateTimeOffset.MinValue);
        _ = _layer.Use<TimeProvider>(clock);
        Step[] steps = Steps();
        StartupCoordinator coordinator = ProvenAttempt(steps);
        var told = new List<long>();
        coordinator.Follow(told.Add);
        StartupCoordinator.Boundary boundary = coordinator.ArmBoundary(Boundary, OnScreenAnimation.Drawn, (Boundary / 100) + 1_000);
        clock.Advance(TimeSpan.FromTicks((Boundary / 100) + ticksAfterTheSample));

        boundary.TryCommit(Boundary, Boundary + 1).Should().BeTrue();
        coordinator.Publish().Should().BeTrue();

        boundary.AtNanoseconds.Should().Be(Boundary, "the boundary keeps the scheduled sample");
        boundary.TransitionNanoseconds.Should().Be(transition);
        coordinator.Online!.Value.AtNanoseconds.Should().Be(transition, "the event carries the transition");
        told.Should().Equal([transition], "and its followers are told that one moment");
    }

    [Fact]
    public void ItsFollowersAreToldOnlyTheCommittedWinnersMoment_OnceEach_AndNothingBeforeTheCommit()
    {
        Step[] steps = Steps();
        StartupCoordinator coordinator = ProvenAttempt(steps);
        var told = new List<long>();
        coordinator.Follow(told.Add);
        StartupCoordinator.Boundary boundary = coordinator.ArmBoundary(Boundary, OnScreenAnimation.Drawn);

        coordinator.Publish().Should().BeFalse();
        told.Should().BeEmpty("no publication without a committed boundary");
        boundary.TryCommit(Boundary - 3, Boundary + 7).Should().BeTrue();
        coordinator.Publish().Should().BeTrue();
        coordinator.Publish().Should().BeTrue();
        coordinator.Follow(told.Add);

        told.Should().Equal([Boundary, Boundary], "the early follower once, the late one at once, both with the winner's moment");
    }

    [Fact]
    public void AnAttemptStartsTheVeryStepsThePlanWasMadeFrom()
    {
        Step[] steps = Steps();
        StartupCoordinator coordinator = Registered(steps);

        _ = coordinator.BeginAttempt(CancellationToken.None);

        steps.Should().OnlyContain(step => step.Started == 1);
        typeof(StartupCoordinator).GetMethod(nameof(StartupCoordinator.BeginAttempt), System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .GetParameters().Should().NotContain(parameter => typeof(System.Collections.IEnumerable).IsAssignableFrom(parameter.ParameterType), "no caller supplies the steps");
    }

    [Fact]
    public async Task AReArmedBoundaryLosingToTheOneItReplaces_PublishesTheWinnersMoment()
    {
        Step[] steps = Steps();
        StartupCoordinator coordinator = ProvenAttempt(steps);
        StartupCoordinator.Boundary first = coordinator.ArmBoundary(Boundary, OnScreenAnimation.Drawn);
        first.TryCommit(Boundary, Boundary + 1).Should().BeTrue();

        FluentActions.Invoking(() => coordinator.ArmBoundary(Boundary + 50, OnScreenAnimation.Drawn)).Should().Throw<InvalidOperationException>();
        coordinator.Publish().Should().BeTrue();
        (await coordinator.WhenOnline).AtNanoseconds.Should().Be(Boundary);
    }

    [Fact]
    public void TheBoundaryAllocatesNothing_SoTheAudioThreadCanAskIt()
    {
        Step[] steps = Steps();
        StartupCoordinator coordinator = Registered(steps);
        _ = coordinator.BeginAttempt(CancellationToken.None);
        StartupCoordinator.Boundary boundary = coordinator.ArmBoundary(Boundary, OnScreenAnimation.Drawn);
        _ = boundary.TryCommit(Boundary - 10, Boundary);

        // The decision reads the registered steps: the lookup makes that list once and then hands it back with nothing
        // allocated, as it does for the owner, which reads it on every pass of the run's loop before any hit.
        _ = ServiceLookup.All<IStartupStep>();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int call = 0; call < 1000; call++)
        {
            _ = boundary.TryCommit(Boundary - 2000 + call, Boundary - 1000 + call);
        }

        long withheld = GC.GetAllocatedBytesForCurrentThread();
        foreach (Step step in steps)
        {
            step.Evidence!.ReportReady();
        }

        long reported = GC.GetAllocatedBytesForCurrentThread();
        bool won = boundary.TryCommit(Boundary, Boundary + 1);
        _ = boundary.TryCommit(Boundary, Boundary + 1);
        long committed = GC.GetAllocatedBytesForCurrentThread();

        (withheld - before).Should().Be(0, "a withheld boundary allocates nothing");
        (committed - reported).Should().Be(0, "the commit allocates nothing");
        won.Should().BeTrue();
    }

    [Fact]
    public async Task ALossRacingTheCommit_HasExactlyOneWinner()
    {
        for (int round = 0; round < 200; round++)
        {
            // Each round's plan is its own steps, registered in a layer of the round's own.
            using TestLayer roundLayer = TestLookup.Begin(Unfaked.Fail);
            Step[] steps = Steps();
            StartupCoordinator coordinator = ProvenAttempt(steps, roundLayer);
            StartupCoordinator.Boundary boundary = coordinator.ArmBoundary(Boundary, OnScreenAnimation.Drawn);
            using var start = new Barrier(2);
            var loss = Task.Run(() =>
            {
                start.SignalAndWait();
                steps[2].Evidence!.ReportLost("the server went down");
            });
            start.SignalAndWait();
            bool committed = boundary.TryCommit(Boundary, Boundary + 1);
            await loss;

            bool lossCounted = string.Equals(coordinator.WaitingFor, "server (the server went down)", StringComparison.Ordinal);
            (lossCounted ^ committed).Should().BeTrue($"round {round}: the loss and the commit cannot both win, and one of them must");
        }
    }

    [Fact]
    public void ABoundaryWhoseMomentWasMissed_Expires_AndCannotLaterSucceed()
    {
        Step[] steps = Steps();
        StartupCoordinator coordinator = ProvenAttempt(steps);
        StartupCoordinator.Boundary boundary = coordinator.ArmBoundary(Boundary, OnScreenAnimation.Drawn);

        boundary.TryCommit(Boundary + 10, Boundary + 20).Should().BeFalse("the first cycle to reach it came after its moment");
        boundary.Decided.Should().BeTrue();
        boundary.TryCommit(Boundary, Boundary + 1).Should().BeFalse("a missed boundary never succeeds on the same schedule");
        coordinator.IsCommitted.Should().BeFalse();
    }

    [Fact]
    public void ACancelledAttempt_IsRejected_EvenAfterEveryStepReportedReady()
    {
        Step[] steps = Steps();
        StartupCoordinator coordinator = Registered(steps);
        using var stop = new CancellationTokenSource();
        _ = coordinator.BeginAttempt(stop.Token);
        foreach (Step step in steps)
        {
            step.Evidence!.ReportReady();
        }

        stop.Cancel();
        steps[1].Evidence!.ReportReady();

        coordinator.ArmBoundary(Boundary, OnScreenAnimation.Drawn).TryCommit(Boundary, Boundary + 1).Should().BeFalse("a cancelled attempt proves nothing");
        coordinator.WaitingFor.Should().Be("graphics (the attempt was cancelled)");
    }

    [Fact]
    public void AStepWhoseStartIsCancelled_IsLostForTheAttempt()
    {
        var cancelled = new Step("server") { Cancelled = true };
        var graphics = new Step("graphics");
        IStartupStep[] plan = [graphics, cancelled];
        StartupCoordinator coordinator = Registered(plan);
        _ = coordinator.BeginAttempt(CancellationToken.None);
        graphics.Evidence!.ReportReady();
        cancelled.Evidence!.ReportReady();

        coordinator.ArmBoundary(Boundary, OnScreenAnimation.Drawn).TryCommit(Boundary, Boundary + 1).Should().BeFalse();
        coordinator.WaitingFor.Should().Be("server (its start was cancelled)");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ABoundaryCannotBeMadeOutsideTheCoordinator_WithAnInventedMoment(bool degraded)
    {
        StartupCoordinator coordinator = ProvenAttempt(Steps());
        StartupCoordinator.Boundary armed = coordinator.ArmBoundary(Boundary, OnScreenAnimation.Drawn);

        FluentActions.Invoking(() => new StartupCoordinator.Boundary(coordinator, new object(), armed.Attempt, armed.Sequence, 1, OnScreenAnimation.Drawn, degraded))
            .Should().Throw<InvalidOperationException>("only the coordinator holds the key that arms a boundary, an ordinary or a degraded one");
        coordinator.IsCommitted.Should().BeFalse();
    }

    [Theory]
    [InlineData("a same-named stand-in")]
    [InlineData("a new step under a new name")]
    public void ARegistryChangedSinceThePlan_IsRefusedBeforeAnyStepStarts(string change)
    {
        Step[] steps = Steps();
        StartupCoordinator coordinator = Registered(steps);
        var added = new Step("speech");
        IStartupStep extra = change switch
        {
            "a same-named stand-in" => new Step(steps[0].Name),
            _ => added,
        };
        _ = _layer.Add(extra);

        FluentActions.Invoking(() => coordinator.BeginAttempt(CancellationToken.None)).Should().Throw<InvalidOperationException>();

        steps.Should().OnlyContain(step => step.Started == 0, "nothing starts once the registry is not exactly the plan");
        added.Started.Should().Be(0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AStepWhoseEvidenceSourceWentAfterThePlanWasMade_IsRefused_AtTheFirstAttemptOrTheRetry(bool retry)
    {
        // The plan's first step is proven by a source (any type stands for it); the registry later holds the same type, under
        // the same name, with none.
        Step[] steps = Steps();
        Step[] planned = [new(steps[0].Name) { SourceType = typeof(object) }, .. steps.Skip(1)];
        StartupCoordinator coordinator = Registered(planned);
        if (retry)
        {
            coordinator.BeginAttempt(CancellationToken.None).Should().Be(1);
        }

        using TestLayer unbound = TestLookup.Begin(Unfaked.Fail);
        _ = unbound.Add<IStartupStep>(steps[0]);
        foreach (Step step in planned.Skip(1))
        {
            _ = unbound.Add<IStartupStep>(step);
        }

        int[] startedBefore = Array.ConvertAll(planned, step => step.Started);
        FluentActions.Invoking(() => coordinator.BeginAttempt(CancellationToken.None)).Should().Throw<InvalidOperationException>()
            .WithMessage($"*'{steps[0].Name}' is proven by no source, not the plan's {nameof(Object)}*");

        steps[0].Started.Should().Be(0, "the unbound step never starts");
        Array.ConvertAll(planned, step => step.Started).Should().Equal(startedBefore, "no step starts once one's source is not the plan's");
    }

    [Fact]
    public void AStepOfAnotherTypeUnderAPlannedStepsName_IsRefusedBeforeAnyStepStarts()
    {
        Step[] steps = Steps();
        StartupCoordinator coordinator = Registered(steps);
        var stranger = new Stranger(steps[0].Name);
        using TestLayer swapped = TestLookup.Begin(Unfaked.Fail);
        _ = swapped.Add<IStartupStep>(stranger);
        foreach (Step step in steps.Skip(1))
        {
            _ = swapped.Add<IStartupStep>(step);
        }

        FluentActions.Invoking(() => coordinator.BeginAttempt(CancellationToken.None)).Should().Throw<InvalidOperationException>()
            .WithMessage($"*'{steps[0].Name}' is a {nameof(Stranger)}, not the plan's {nameof(Step)}*");

        steps.Should().OnlyContain(step => step.Started == 0, "nothing starts once a planned step's name is held by another type");
        stranger.Started.Should().Be(0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnOrdinaryBoundary_RefusesWhileTheStepPermittedToStartDegradedIsUnprovenOrLost(bool lost)
    {
        Step[] steps = Steps();
        StartupCoordinator coordinator = PermittingBrowserAudio(steps);
        _ = coordinator.BeginAttempt(CancellationToken.None);
        ProveAllBut(steps, "browser audio");
        if (lost)
        {
            Named(steps, "browser audio").Evidence!.ReportLost("its lead was silent");
        }

        coordinator.MandatoryProven.Should().BeTrue();
        coordinator.IsMandatoryLost.Should().BeFalse("the lost step is the one permitted to start degraded");
        coordinator.ArmBoundary(Boundary, OnScreenAnimation.Drawn).TryCommit(Boundary, Boundary + 1).Should().BeFalse("an ordinary boundary needs every result, the permitted step's too");
        coordinator.IsCommitted.Should().BeFalse();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ADegradedBoundary_CommitsWithEveryMandatoryResultProven_AndThePermittedStepUnprovenOrLost_NamingItInTheEvent(bool lost)
    {
        Step[] steps = Steps();
        StartupCoordinator coordinator = PermittingBrowserAudio(steps);
        _ = coordinator.BeginAttempt(CancellationToken.None);
        ProveAllBut(steps, "browser audio");
        if (lost)
        {
            Named(steps, "browser audio").Evidence!.ReportLost("its lead was silent");
        }

        coordinator.ArmDegradedBoundary(Boundary, OnScreenAnimation.Drawn).TryCommit(Boundary, Boundary + 1).Should().BeTrue();
        coordinator.Publish().Should().BeTrue();
        OnlineEvent online = coordinator.Online!.Value;
        online.Degraded.Should().Equal(["browser audio"], "the event names the step the start went online without");
        online.Evidence[online.Steps.ToList().IndexOf("browser audio")].Should().Be(lost ? "unproven: its lead was silent" : "unproven", "the evidence names the step unproven, with its loss's fixed description when it was lost");
        online.Causes.Should().Equal([lost ? "its lead was silent" : null], "the event keeps the loss as it was reported");
        online.Evidence.Where((_, index) => index != online.Steps.ToList().IndexOf("browser audio")).Should().Equal(steps.Where(step => step is not PermittedStep).Select(step => step.Proof), "every other step's evidence is its proof");
        online.Attempt.Should().Be(1);
        online.AtNanoseconds.Should().Be(Boundary);
    }

    [Theory]
    [InlineData("failed")]
    [InlineData("cancelled")]
    [InlineData("undeclared")]
    public void AnUnprovenStepsEvidence_NamesOnlyAFixedDescription_WhileTheEventKeepsTheLossAsReported(string loss)
    {
        // An error whose own text holds quotes and a line break: it never reaches the evidence, only the event's causes.
        const string Message = "the page said \"no\"\nand stopped";
        Step[] steps =
        [
            new("graphics"), new("page"), new("server"),
            new PermittedStep("browser audio") { Failure = loss is "failed" ? new InvalidOperationException(Message) : null, Cancelled = loss is "cancelled" },
            new("mixer output"),
        ];
        StartupCoordinator coordinator = PermittingBrowserAudio(steps);
        _ = coordinator.BeginAttempt(CancellationToken.None);
        ProveAllBut(steps, "browser audio");
        if (loss is "undeclared")
        {
            Named(steps, "browser audio").Evidence!.ReportLost(Message);
        }

        coordinator.ArmDegradedBoundary(Boundary, OnScreenAnimation.Drawn).TryCommit(Boundary, Boundary + 1).Should().BeTrue();
        coordinator.Publish().Should().BeTrue();
        string evidence = loss switch
        {
            "failed" => "unproven: its start failed",
            "cancelled" => "unproven: its start was cancelled",
            _ => "unproven",
        };
        string cause = loss switch
        {
            "failed" => "failed: " + Message,
            "cancelled" => "its start was cancelled",
            _ => Message,
        };
        OnlineEvent online = coordinator.Online!.Value;
        online.Degraded.Should().ContainSingle().Which.Should().Be("browser audio");
        online.Evidence[online.Steps.ToList().IndexOf("browser audio")].Should().Be(evidence, "only a fixed description follows unproven; text the permission does not declare is unproven alone");
        online.Causes.Should().ContainSingle().Which.Should().Be(cause, "the event keeps the loss as it was reported, the error's own text included");
        online.Evidence.Should().OnlyContain(text => !text.Contains('"') && !text.Contains('\n') && !text.Contains('\r'), "no evidence can break the online line's quoted field");
    }

    [Fact]
    public void ADegradedBoundaryWhoseStepWasProvenAfterAll_CommitsWithNothingDegraded()
    {
        Step[] steps = Steps();
        StartupCoordinator coordinator = PermittingBrowserAudio(steps);
        _ = coordinator.BeginAttempt(CancellationToken.None);
        ProveAllBut(steps, "none");

        coordinator.ArmDegradedBoundary(Boundary, OnScreenAnimation.Drawn).TryCommit(Boundary, Boundary + 1).Should().BeTrue();
        coordinator.Publish().Should().BeTrue();
        coordinator.Online!.Value.Degraded.Should().BeEmpty("a step proven by the commit is not one the start went without");
        coordinator.Online!.Value.Causes.Should().BeEmpty();
        coordinator.Online!.Value.Evidence.Should().Equal(steps.Select(step => step.Proof), "every step's evidence is its proof");
    }

    [Theory]
    [InlineData("graphics", false)]
    [InlineData("page", false)]
    [InlineData("server", false)]
    [InlineData("mixer output", false)]
    [InlineData("graphics", true)]
    [InlineData("page", true)]
    [InlineData("server", true)]
    [InlineData("mixer output", true)]
    public void ADegradedBoundary_RefusesWhileAnyMandatoryStepIsUnprovenOrLost(string mandatory, bool lost)
    {
        Step[] steps = Steps();
        StartupCoordinator coordinator = PermittingBrowserAudio(steps);
        _ = coordinator.BeginAttempt(CancellationToken.None);
        ProveAllBut(steps, mandatory, "browser audio");
        if (lost)
        {
            Named(steps, mandatory).Evidence!.ReportLost("it failed");
        }

        coordinator.MandatoryProven.Should().BeFalse();
        coordinator.IsMandatoryLost.Should().Be(lost);
        coordinator.ArmDegradedBoundary(Boundary, OnScreenAnimation.Drawn).TryCommit(Boundary, Boundary + 1).Should().BeFalse("a mandatory step always blocks, the mixer output's failure among them");
        coordinator.IsCommitted.Should().BeFalse();
        coordinator.WaitingFor.Should().StartWith(mandatory, "the start names the mandatory step it lacks");
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public void WhileADegradedStartIsBlocked_TheMandatoryCauseIsNamedBeforeThePermittedOne(bool audioLost, bool outputLost)
    {
        // The browser audio step comes before the mixer output in the plan; the mixer output (Denice Audio) still blocks a
        // degraded start, so it is named first whether the browser audio's result is lost or missing.
        Step[] steps = Steps();
        StartupCoordinator coordinator = PermittingBrowserAudio(steps);
        _ = coordinator.BeginAttempt(CancellationToken.None);
        ProveAllBut(steps, "browser audio", "mixer output");
        if (audioLost)
        {
            Named(steps, "browser audio").Evidence!.ReportLost("its lead was silent");
        }

        if (outputLost)
        {
            Named(steps, "mixer output").Evidence!.ReportLost("the output failed");
        }

        coordinator.WaitingFor.Should().Be(outputLost ? "mixer output (the output failed)" : "mixer output", "the mandatory cause comes before the permitted one");
        coordinator.IsLost.Should().Be(audioLost || outputLost);
        coordinator.IsMandatoryLost.Should().Be(outputLost);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WithNoPermissionRegistered_TheFirstLossThenTheFirstUnprovenStepIsNamed_AsBefore(bool lost)
    {
        Step[] steps = Steps();
        StartupCoordinator coordinator = Registered(steps);
        _ = coordinator.BeginAttempt(CancellationToken.None);
        ProveAllBut(steps, "browser audio", "mixer output");
        if (lost)
        {
            Named(steps, "mixer output").Evidence!.ReportLost("the output failed");
        }

        coordinator.WaitingFor.Should().Be(lost ? "mixer output (the output failed)" : "browser audio", "a strict plan names a loss before any step still unproven, else the first unproven");
    }

    [Fact]
    public void OnlyARegistrationPermitsAStepToStartDegraded_NotTheStepItself()
    {
        // The same steps with no permission registered: a step named as production's browser audio is no less mandatory.
        Step[] steps = Steps();
        StartupCoordinator coordinator = Registered(steps);
        _ = coordinator.BeginAttempt(CancellationToken.None);
        ProveAllBut(steps, "browser audio");

        coordinator.MandatoryProven.Should().BeFalse("without a registered permission every step is mandatory");
        FluentActions.Invoking(() => coordinator.ArmDegradedBoundary(Boundary, OnScreenAnimation.Drawn)).Should().Throw<InvalidOperationException>()
            .WithMessage("*No step of the start's plan is permitted to start degraded*");
        coordinator.ArmBoundary(Boundary, OnScreenAnimation.Drawn).TryCommit(Boundary, Boundary + 1).Should().BeFalse();
    }

    [Fact]
    public void APermissionForAStepThePlanDoesNotRegister_OrOneRegisteredTwice_IsRefusedWhenThePlanIsMade()
    {
        Step[] steps = Steps();
        using (TestLayer outside = TestLookup.Begin(Unfaked.Fail))
        {
            foreach (IStartupStep step in steps)
            {
                _ = outside.Add(step);
            }

            _ = outside.Add(new StartupCoordinator.DegradedPermission(typeof(Stranger)));
            FluentActions.Invoking(() => StartupCoordinator.Create(Run, static _ => null)).Should().Throw<InvalidOperationException>()
                .WithMessage("*registered for Stranger, which 0 steps of the plan are*", "a permission names the type of a step the plan registers");
        }

        using (TestLayer shared = TestLookup.Begin(Unfaked.Fail))
        {
            foreach (IStartupStep step in steps)
            {
                _ = shared.Add(step);
            }

            _ = shared.Add(new StartupCoordinator.DegradedPermission(typeof(Step)));
            FluentActions.Invoking(() => StartupCoordinator.Create(Run, static _ => null)).Should().Throw<InvalidOperationException>()
                .WithMessage("*registered for Step, which 4 steps of the plan are: it must name exactly one*", "a type several steps share names no one step");
        }

        using TestLayer twice = TestLookup.Begin(Unfaked.Fail);
        foreach (IStartupStep step in steps)
        {
            _ = twice.Add(step);
        }

        _ = twice.Add(new StartupCoordinator.DegradedPermission(typeof(PermittedStep)));
        _ = twice.Add(new StartupCoordinator.DegradedPermission(typeof(PermittedStep)));
        FluentActions.Invoking(() => StartupCoordinator.Create(Run, static _ => null)).Should().Throw<InvalidOperationException>()
            .WithMessage("*'browser audio' to start degraded is registered twice*");
    }

    [Fact]
    public void APermissionGrantedAfterThePlanWasMade_IsRefusedBeforeAnyStepStarts()
    {
        Step[] steps = Steps();
        StartupCoordinator coordinator = Registered(steps);
        _ = _layer.Add(new StartupCoordinator.DegradedPermission(typeof(PermittedStep)));

        FluentActions.Invoking(() => coordinator.BeginAttempt(CancellationToken.None)).Should().Throw<InvalidOperationException>()
            .WithMessage("*permissions to start degraded are not the plan's*");
        steps.Should().OnlyContain(step => step.Started == 0, "the refused attempt starts nothing");
    }

    [Fact]
    public void ADegradedBoundary_DecidesNothingBeforeItsMoment_ExpiresOnceMissed_AndCannotLaterSucceed()
    {
        Step[] steps = Steps();
        StartupCoordinator coordinator = PermittingBrowserAudio(steps);
        _ = coordinator.BeginAttempt(CancellationToken.None);
        ProveAllBut(steps, "browser audio");
        StartupCoordinator.Boundary early = coordinator.ArmDegradedBoundary(Boundary, OnScreenAnimation.Drawn);

        early.TryCommit(Boundary - 10, Boundary).Should().BeFalse("a cycle that ends at the boundary's moment comes before it");
        early.Decided.Should().BeFalse("nothing is decided before the moment, so no degraded start can come early");
        early.TryCommit(Boundary + 1, Boundary + 10).Should().BeFalse("the cycle that holds the moment was missed");
        early.IsRefused.Should().BeTrue();
        early.TryCommit(Boundary, Boundary + 1).Should().BeFalse("a missed boundary never succeeds later");
        coordinator.IsCommitted.Should().BeFalse();
    }

    [Fact]
    public void ADegradedBoundaryOfAnEarlierAttempt_CannotCommit_AndAStaleReportCannotProveTheCurrentOne()
    {
        Step[] steps = Steps();
        StartupCoordinator coordinator = PermittingBrowserAudio(steps);
        _ = coordinator.BeginAttempt(CancellationToken.None);
        ProveAllBut(steps, "browser audio");
        StartupCoordinator.Boundary first = coordinator.ArmDegradedBoundary(Boundary, OnScreenAnimation.Drawn);
        IStartupEvidence firstServer = Named(steps, "server").Evidence!;

        _ = coordinator.BeginAttempt(CancellationToken.None);
        ProveAllBut(steps, "browser audio", "server");
        firstServer.ReportReady();

        first.TryCommit(Boundary, Boundary + 1).Should().BeFalse("the first attempt's boundary is stale");
        coordinator.ArmDegradedBoundary(Boundary, OnScreenAnimation.Drawn).TryCommit(Boundary, Boundary + 1).Should().BeFalse("the first attempt's server report does not prove the second's");
        coordinator.WaitingFor.Should().Be("server");
    }

    [Fact]
    public void ADegradedCommit_IsTheOneRelease_NoBoundaryOrAttemptFollowsIt_AndLaterEvidenceChangesNothing()
    {
        Step[] steps = Steps();
        StartupCoordinator coordinator = PermittingBrowserAudio(steps);
        _ = coordinator.BeginAttempt(CancellationToken.None);
        ProveAllBut(steps, "browser audio");
        StartupCoordinator.Boundary boundary = coordinator.ArmDegradedBoundary(Boundary, OnScreenAnimation.Drawn);
        boundary.TryCommit(Boundary, Boundary + 1).Should().BeTrue();

        boundary.TryCommit(Boundary, Boundary + 1).Should().BeFalse("only the one call that committed is told it did");
        Named(steps, "browser audio").Evidence!.ReportReady();
        Named(steps, "graphics").Evidence!.ReportLost("it went down");
        coordinator.Publish().Should().BeTrue();
        coordinator.Online!.Value.Degraded.Should().Equal(["browser audio"], "a late proof does not rewrite what the start went online without");
        FluentActions.Invoking(() => coordinator.ArmDegradedBoundary(Boundary + 5, OnScreenAnimation.Drawn)).Should().Throw<InvalidOperationException>();
        FluentActions.Invoking(() => coordinator.ArmBoundary(Boundary + 5, OnScreenAnimation.Drawn)).Should().Throw<InvalidOperationException>();
        FluentActions.Invoking(() => coordinator.BeginAttempt(CancellationToken.None)).Should().Throw<InvalidOperationException>();
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(0, false)]
    public void ACycleDecidingABoundaryBeforeItsCommitLimit_Commits_AndOneAtTheLimitWithTheSameFrameRange_IsRefusedAsExpired(long ticksBeforeLimit, bool commits)
    {
        // A late cycle keeps its original frame range: only the clock, read in the cycle, tells it came too late. The clock's
        // 100 ns ticks count from nanosecond zero, the synthesized cycle's own time.
        var clock = new FakeTimeProvider(DateTimeOffset.MinValue);
        _ = _layer.Use<TimeProvider>(clock);
        Step[] steps = Steps();
        StartupCoordinator coordinator = PermittingBrowserAudio(steps);
        _ = coordinator.BeginAttempt(CancellationToken.None);
        ProveAllBut(steps, "browser audio");
        long limit = clock.GetTimestamp() + 1_000;
        StartupCoordinator.Boundary boundary = coordinator.ArmDegradedBoundary(Boundary, OnScreenAnimation.Drawn, limit);

        clock.Advance(TimeSpan.FromTicks(1_000 - ticksBeforeLimit));
        clock.GetTimestamp().Should().Be(limit - ticksBeforeLimit, "the fake clock's timestamps are its ticks");

        boundary.TryCommit(Boundary, Boundary + 1).Should().Be(commits);
        boundary.Expired.Should().Be(!commits);
        coordinator.IsCommitted.Should().Be(commits);
        coordinator.Publish().Should().Be(commits);
        coordinator.Online?.AtNanoseconds.Should().Be((limit - ticksBeforeLimit) * 100, "a cycle decided after its scheduled sample is the transition at the decision's clock reading");
    }

    [Theory]
    [InlineData("its checks stall past the limit")]
    [InlineData("the mixer output is lost in the cycle")]
    [InlineData("the stall is reported during its checks")]
    public void ACycleWhoseChecksStallPastTheLimit_OrThatLosesAMandatoryStep_NeverCommits_ADegradedBoundaryEither(string during)
    {
        var clock = new FakeTimeProvider(DateTimeOffset.MinValue);
        _ = _layer.Use<TimeProvider>(clock);
        long limit = clock.GetTimestamp() + 1_000;
        Step[] steps =
        [
            new("graphics"),
            new PermittedStep("browser audio"),
            new CheckStep("mixer output", output =>
            {
                switch (during)
                {
                    case "its checks stall past the limit":
                        clock.Advance(TimeSpan.FromTicks(1_000));
                        break;
                    case "the mixer output is lost in the cycle":
                        output.Evidence!.ReportLost("the output failed in the hit's cycle");
                        break;
                    default:
                        // The owner's watcher, at the limit, while this cycle is still inside its checks.
                        output.Evidence!.ReportLost("Denice Audio did not supply the final output cycle within 200 ms of its scheduled handoff");
                        break;
                }
            }),
        ];
        StartupCoordinator coordinator = PermittingBrowserAudio(steps);
        _ = coordinator.BeginAttempt(CancellationToken.None);
        ProveAllBut(steps, "browser audio");
        StartupCoordinator.Boundary boundary = coordinator.ArmDegradedBoundary(Boundary, OnScreenAnimation.Drawn, limit);

        boundary.TryCommit(Boundary, Boundary + 1).Should().BeFalse();
        boundary.Expired.Should().Be(string.Equals(during, "its checks stall past the limit", StringComparison.Ordinal));
        coordinator.IsCommitted.Should().BeFalse();
        coordinator.Publish().Should().BeFalse("nothing went online, so nothing is published");
    }

    [Fact]
    public void AStallReportedAfterTheCommitWon_ChangesNothing_TheDegradedStartPublishesOnceWithItsFrozenEvidence()
    {
        using var stop = new CancellationTokenSource();
        Step[] steps = Steps();
        StartupCoordinator coordinator = PermittingBrowserAudio(steps);
        _ = coordinator.BeginAttempt(stop.Token);
        ProveAllBut(steps, "browser audio");
        Named(steps, "browser audio").Evidence!.ReportLost("its lead was silent");
        coordinator.ArmDegradedBoundary(Boundary, OnScreenAnimation.Drawn).TryCommit(Boundary, Boundary + 1).Should().BeTrue();

        // The owner's watcher reports the output lost and cancels the attempt only after the cycle's commit, and a late report
        // proves the browser audio step: none of it changes what went online.
        Named(steps, "mixer output").Evidence!.ReportLost("Denice Audio did not supply the final output cycle within 200 ms of its scheduled handoff");
        stop.Cancel();
        Named(steps, "browser audio").Evidence!.ReportReady();

        coordinator.IsCommitted.Should().BeTrue();
        coordinator.IsMandatoryLost.Should().BeFalse();
        coordinator.Publish().Should().BeTrue();
        OnlineEvent online = coordinator.Online!.Value;
        online.Degraded.Should().Equal(["browser audio"], "only the browser audio step went online unproven");
        online.Evidence[online.Steps.ToList().IndexOf("browser audio")].Should().Be("unproven: its lead was silent", "the evidence is the committed state's, whatever came later");
        coordinator.Publish().Should().BeTrue();
        coordinator.Online!.Value.Should().Be(online, "the one event, published once");
    }

    [Fact]
    public void AResumedCycleAfterItsAttemptWasCancelled_NeverCommits_ADegradedBoundaryEither()
    {
        using var stop = new CancellationTokenSource();
        Step[] steps = Steps();
        StartupCoordinator coordinator = PermittingBrowserAudio(steps);
        _ = coordinator.BeginAttempt(stop.Token);
        ProveAllBut(steps, "browser audio");
        StartupCoordinator.Boundary boundary = coordinator.ArmDegradedBoundary(Boundary, OnScreenAnimation.Drawn);

        stop.Cancel();

        boundary.TryCommit(Boundary, Boundary + 1).Should().BeFalse("the cancellation marked every step lost, the mandatory ones too");
        coordinator.IsCommitted.Should().BeFalse();
        coordinator.IsMandatoryLost.Should().BeTrue();
        coordinator.Publish().Should().BeFalse();
    }

    private static Step[] Steps() => [new("graphics"), new("page"), new("server"), new PermittedStep("browser audio"), new("mixer output")];

    private static Step Named(Step[] steps, string name) => steps.Single(step => string.Equals(step.Name, name, StringComparison.Ordinal));

    // Every step reports ready through its current handle but the ones named.
    private static void ProveAllBut(Step[] steps, params string[] unproven)
    {
        foreach (Step step in steps.Where(step => !unproven.Contains(step.Name, StringComparer.Ordinal)))
        {
            step.Evidence!.ReportReady();
        }
    }

    // The plan made from exactly these registered steps, in a layer of their own.
    private static StartupCoordinator PlanOf(params IStartupStep[] steps)
    {
        using TestLayer plan = TestLookup.Begin(Unfaked.Fail);
        foreach (IStartupStep step in steps)
        {
            _ = plan.Add(step);
        }

        return StartupCoordinator.Create(Run, static _ => null);
    }

    // One cycle of the hit alone, as the mixer adds it: its left channel.
    private static float[] MixCycle(CueHit cue, long cycleFrame, int frames)
    {
        var left = new float[frames];
        var right = new float[frames];
        cue.MixInto(left, right, cycleFrame);
        return left;
    }

    private StartupCoordinator ProvenAttempt(Step[] steps, TestLayer? layer = null)
    {
        StartupCoordinator coordinator = Registered(steps, layer);
        _ = coordinator.BeginAttempt(CancellationToken.None);
        foreach (Step step in steps)
        {
            step.Evidence!.ReportReady();
        }

        return coordinator;
    }

    // Registers the plan's steps as production does, with the registration's permission for the browser audio step to start
    // degraded beside it.
    private StartupCoordinator PermittingBrowserAudio(Step[] steps)
    {
        foreach (IStartupStep step in steps)
        {
            _ = _layer.Add(step);
        }

        _ = _layer.Add(new StartupCoordinator.DegradedPermission(typeof(PermittedStep), "its lead was silent"));
        return StartupCoordinator.Create(Run, static _ => null);
    }

    // Registers the plan's steps in the test's layer, as production registers them; the coordinator reads them itself.
    private StartupCoordinator Registered(IStartupStep[] steps, TestLayer? layer = null)
    {
        foreach (IStartupStep step in steps)
        {
            _ = (layer ?? _layer).Add(step);
        }

        return StartupCoordinator.Create(Run, static _ => null);
    }

    /// <summary>A registered step that keeps its latest evidence handle, and can fail its start or throw from it.</summary>
    private class Step(string name) : IStartupStep
    {
        public string Name { get; } = name;

        public string Proof => Name + "'s evidence";

        public Type? Source => SourceType;

        internal Type? SourceType { get; init; }

        internal IStartupEvidence? Evidence { get; private set; }

        internal int Started { get; private set; }

        internal Exception? Failure { get; init; }

        internal Exception? Thrown { get; init; }

        internal bool Cancelled { get; init; }

        public Task StartAsync(IStartupEvidence evidence, CancellationToken stop)
        {
            Evidence = evidence;
            Started++;
            if (Thrown is not null)
            {
                throw Thrown;
            }

            if (Cancelled)
            {
                return Task.FromCanceled(new CancellationToken(canceled: true));
            }

            return Failure is null ? Task.CompletedTask : Task.FromException(Failure);
        }
    }

    /// <summary>The one step of its own type in <see cref="Steps"/>, which a test's registration may permit to start degraded.</summary>
    private sealed class PermittedStep(string name) : Step(name);

    /// <summary>A step whose check runs inside the boundary's decision, before its commit, as the mixer output step's does.</summary>
    private sealed class CheckStep(string name, Action<CheckStep> check) : Step(name), IStartupCommitCheck
    {
        public void CheckBeforeCommit() => check(this);
    }

    /// <summary>A step of another type than the plan's, under a planned step's name.</summary>
    private sealed class Stranger(string name) : IStartupStep
    {
        public string Name { get; } = name;

        public string Proof => Name + " from a stranger";

        public Type? Source => null;

        internal int Started { get; private set; }

        public Task StartAsync(IStartupEvidence evidence, CancellationToken stop)
        {
            Started++;
            return Task.CompletedTask;
        }
    }
}
