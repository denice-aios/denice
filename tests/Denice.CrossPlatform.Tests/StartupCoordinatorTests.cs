// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Desktop.Startup;
using Denice.TestHelpers;
using FluentAssertions;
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

    [Fact]
    public void ABoundaryCannotBeMadeOutsideTheCoordinator_WithAnInventedMoment()
    {
        StartupCoordinator coordinator = ProvenAttempt(Steps());
        StartupCoordinator.Boundary armed = coordinator.ArmBoundary(Boundary, OnScreenAnimation.Drawn);

        FluentActions.Invoking(() => new StartupCoordinator.Boundary(coordinator, new object(), armed.Attempt, armed.Sequence, 1, OnScreenAnimation.Drawn))
            .Should().Throw<InvalidOperationException>("only the coordinator holds the key that arms a boundary");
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

    private static Step[] Steps() => [new("graphics"), new("page"), new("server"), new("browser audio"), new("mixer output")];

    // The plan made from exactly these registered steps, in a layer of their own.
    private static StartupCoordinator PlanOf(params IStartupStep[] steps)
    {
        using TestLayer plan = TestLookup.Begin(Unfaked.Fail);
        foreach (IStartupStep step in steps)
        {
            _ = plan.Add(step);
        }

        return StartupCoordinator.Create(Run);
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

    // Registers the plan's steps in the test's layer, as production registers them; the coordinator reads them itself.
    private StartupCoordinator Registered(IStartupStep[] steps, TestLayer? layer = null)
    {
        foreach (IStartupStep step in steps)
        {
            _ = (layer ?? _layer).Add(step);
        }

        return StartupCoordinator.Create(Run);
    }

    /// <summary>A registered step that keeps its latest evidence handle, and can fail its start.</summary>
    private sealed class Step(string name) : IStartupStep
    {
        public string Name { get; } = name;

        public string Proof => Name + "'s evidence";

        internal IStartupEvidence? Evidence { get; private set; }

        internal int Started { get; private set; }

        internal Exception? Failure { get; init; }

        internal bool Cancelled { get; init; }

        public Task StartAsync(IStartupEvidence evidence, CancellationToken stop)
        {
            Evidence = evidence;
            Started++;
            if (Cancelled)
            {
                return Task.FromCanceled(new CancellationToken(canceled: true));
            }

            return Failure is null ? Task.CompletedTask : Task.FromException(Failure);
        }
    }
}
