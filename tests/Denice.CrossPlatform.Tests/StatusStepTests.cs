// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Desktop.Startup;
using Denice.TestHelpers;
using FluentAssertions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The start steps proven by a status part being Up, read by the run's main loop through their shared watch and the real
/// coordinator. Unbound steps (<see cref="Run"/>, driven by the status door alone) are proven by Up alone; bound steps
/// (<see cref="RunBound"/>, as production makes every one) also need their source's evidence from after the attempt began,
/// a fake source standing in for the graphics watch, the server's ready snapshot and the page watch. Production makes one
/// attempt (StartupOwner.Begin): every case that begins another simulates a retry, so its evidence rules hold when retries
/// come.
/// </summary>
public sealed class StatusStepTests
{
    private const long Boundary = 1_000_000;

    [Fact]
    public void APartThatIsUp_ProvesItsStep_AndOneThatWasNeverUp_KeepsTheStartWaiting() => Run((status, coordinator, steps) =>
    {
        status.Report(IStatus.WebEngineGraphics, PartState.Up, "flowing");
        status.Report(IStatus.WebEnginePage, PartState.Down, "loading");
        Observe(steps);

        coordinator.WaitingFor.Should().Be(IStatus.WebServerApplication, "a part that never reported leaves its step waiting");
        coordinator.ArmBoundary(Boundary, OnScreenAnimation.Drawn).TryCommit(Boundary, Boundary + 1).Should().BeFalse();
    });

    [Fact]
    public void EveryPartUp_LetsTheArmedBoundaryCommit() => Run((status, coordinator, steps) =>
    {
        AllUp(status, steps);

        coordinator.ArmBoundary(Boundary, OnScreenAnimation.Drawn).TryCommit(Boundary, Boundary + 1).Should().BeTrue();
    });

    [Fact]
    public void APartGoingDownOnceProven_KeepsItsProof_AndTheBoundaryCommits() => Run((status, coordinator, steps) =>
    {
        // Proven once for the start: the part's later Down belongs to its degraded status and recovery, not to the start.
        AllUp(status, steps);
        status.Report(IStatus.WebEngineGraphics, PartState.Down, "the graphics process exited");
        Observe(steps);

        steps.Should().OnlyContain(step => step.Proven);
        coordinator.WaitingFor.Should().Be("the final boundary to be planned", "every step stays proven; only the boundary is left");
        coordinator.ArmBoundary(Boundary, OnScreenAnimation.Drawn).TryCommit(Boundary, Boundary + 1).Should().BeTrue("a later Down alone never holds the transition");
    });

    [Fact]
    public void ALaterAttempt_IsProvenAgainByThePartBeingUp() => RunBound((status, coordinator, steps, bound) =>
    {
        // A simulated retry after the graphics were lost: the new attempt's graphics are a new process; the server and the
        // page stayed healthy and are observed again where they stand (the page checked again), never forced down.
        bound.Prove(status, steps, process: 1, losses: 0);
        status.Report(IStatus.WebEngineGraphics, PartState.Down, "the graphics process exited");
        bound.Graphics.Current = null;
        Observe(steps);

        _ = coordinator.BeginAttempt(CancellationToken.None);
        Observe(steps);
        steps.Should().OnlyContain(step => !step.Proven, "every Up standing when the attempt began rests on evidence from before it");

        bound.Prove(status, steps, process: 2, losses: 1);

        steps.Should().OnlyContain(step => step.Proven, "each part is Up with its source's evidence from after the attempt began");
        coordinator.ArmBoundary(Boundary, OnScreenAnimation.Drawn).TryCommit(Boundary, Boundary + 1).Should().BeTrue();
    });

    [Fact]
    public void ABoundAttempt_AsksItsSourcesForEvidenceFromAfterItBegan() => RunBound((status, coordinator, steps, bound) =>
    {
        bound.Graphics.Wanted.Should().Equal([bound.BegunAt], "the graphics are asked to be seen drawing afresh, not forced down");
        bound.Page.Wanted.Should().Equal([bound.BegunAt], "the page is asked to be checked again where it stands");
        bound.Server.Wanted.Should().Equal([bound.BegunAt], "the server's binding is asked to be renewed by that check");
    });

    [Fact]
    public void ABoundUp_WithOnlyEvidenceFromBeforeTheAttempt_ProvesNothing_UntilFreshEvidenceComes() => RunBound((status, coordinator, steps, bound) =>
    {
        // The sources' evidence was observed before the attempt began, as a bare Up carried over would be.
        bound.Graphics.Current = new StatusIdentity(1, 0, bound.BegunAt - 1);
        bound.Page.Current = new StatusIdentity(1, 0, bound.BegunAt);
        bound.Server.Current = new StatusIdentity(1, 0, bound.BegunAt - 1);
        AllUp(status, steps);

        steps[0].Proven.Should().BeFalse("evidence from before the attempt proves nothing about it");
        steps[2].Proven.Should().BeFalse("evidence from the attempt's very moment is not from after it");
        steps[1].Proven.Should().BeFalse("a ready snapshot bound to a page check from before the attempt proves nothing about it");
        coordinator.ArmBoundary(Boundary, OnScreenAnimation.Drawn).TryCommit(Boundary, Boundary + 1).Should().BeFalse();

        bound.Prove(status, steps, process: 1, losses: 0);
        steps.Should().OnlyContain(step => step.Proven, "the same healthy process and page, observed again after the attempt began");
        coordinator.ArmBoundary(Boundary + 10, OnScreenAnimation.Drawn).TryCommit(Boundary + 10, Boundary + 11).Should().BeTrue();
    });

    [Fact]
    public void ABoundStep_WhoseSourceMovesOnAfterItsProof_KeepsIt_AndTheBoundaryCommits() => RunBound((status, coordinator, steps, bound) =>
    {
        bound.Prove(status, steps, process: 1, losses: 0);
        StartupCoordinator.Boundary boundary = coordinator.ArmBoundary(Boundary, OnScreenAnimation.Drawn);

        // A new graphics process after the proof: its health is the graphics status's from here on.
        bound.Graphics.Current = new StatusIdentity(2, 1, bound.Clock.GetTimestamp());
        Observe(steps);

        steps[0].Proven.Should().BeTrue();
        steps[0].Proof.Should().Be("graphics 1/0", "the proof names what proved the step for this start");
        boundary.TryCommit(Boundary, Boundary + 1).Should().BeTrue();
    });

    [Fact]
    public void ABoundServer_WhoseReadySnapshotMovesOnAfterItsProof_DoesNotHoldTheCommit() => RunBound((status, coordinator, steps, bound) =>
    {
        bound.Prove(status, steps, process: 1, losses: 0);
        StartupCoordinator.Boundary boundary = coordinator.ArmBoundary(Boundary, OnScreenAnimation.Drawn);

        bound.Server.Current = null;

        boundary.TryCommit(Boundary, Boundary + 1).Should().BeTrue("the server proved ready for this start; its later health is its status's");
    });

    [Fact]
    public void ABoundPage_ChangedOnAPassAfterItsProof_StaysProven() => RunBound((status, coordinator, steps, bound) =>
    {
        bound.Prove(status, steps, process: 1, losses: 0);
        bound.Page.Current = null;

        Observe(steps);

        steps[2].Proven.Should().BeTrue("the page proved ready for this start once");
        coordinator.IsLost.Should().BeFalse();
    });

    [Fact]
    public void EachStepsProof_NamesTheEvidenceItsSourceWrote() => RunBound((status, coordinator, steps, bound) =>
    {
        bound.Prove(status, steps, process: 3, losses: 0);

        steps.Select(step => step.Proof).Should().Equal("graphics 3/0", "server 2/0", "page 2/0");
    });

    [Fact]
    public void ANameThatIsNotAStatusPart_IsRefused() =>
        FluentActions.Invoking(() => new StatusStep("webengine.audio")).Should().Throw<ArgumentException>();

    [Fact]
    public void ADownThenUpAfterEveryPartWasProven_DoesNotHoldTheCommit() => Run((status, coordinator, steps) =>
    {
        AllUp(status, steps);
        status.Report(IStatus.WebEngineGraphics, PartState.Down, "the graphics process exited");
        status.Report(IStatus.WebEngineGraphics, PartState.Up, "a new graphics process is flowing");
        Observe(steps);

        coordinator.ArmBoundary(Boundary, OnScreenAnimation.Drawn).TryCommit(Boundary, Boundary + 1).Should().BeTrue("the recovery belongs to the graphics status");
    });

    [Fact]
    public void AProvenPartReadDownByAPassBeforeEveryPartIsUp_KeepsItsProof() => Run((status, coordinator, steps) =>
    {
        status.Report(IStatus.WebEngineGraphics, PartState.Up, "the graphics process is flowing");
        Observe(steps);
        status.Report(IStatus.WebEngineGraphics, PartState.Down, "the graphics process exited");
        Observe(steps);
        status.Report(IStatus.WebEngineGraphics, PartState.Up, "a new graphics process is flowing");
        AllUp(status, steps);

        coordinator.ArmBoundary(Boundary, OnScreenAnimation.Drawn).TryCommit(Boundary, Boundary + 1).Should().BeTrue("the graphics step was proven once for this start, before its Down");
    });

    [Fact]
    public void ADownReportedAfterTheLastPass_ButBeforeTheCommit_DoesNotWithholdIt() => Run((status, coordinator, steps) =>
    {
        AllUp(status, steps);
        StartupCoordinator.Boundary boundary = coordinator.ArmBoundary(Boundary, OnScreenAnimation.Drawn);
        status.Report(IStatus.WebEnginePage, PartState.Down, "the renderer exited");

        boundary.TryCommit(Boundary, Boundary + 1).Should().BeTrue("a Down alone after the proof never holds the transition");
    });

    [Fact]
    public void ADownAndUpBeforeTheCommit_AfterTheProof_LetsItCommit_AndTheStepStaysProven() => Run((status, coordinator, steps) =>
    {
        AllUp(status, steps);
        StartupCoordinator.Boundary boundary = coordinator.ArmBoundary(Boundary, OnScreenAnimation.Drawn);
        status.Report(IStatus.WebEnginePage, PartState.Down, "the renderer exited");
        status.Report(IStatus.WebEnginePage, PartState.Up, "a new renderer is up");
        boundary.TryCommit(Boundary, Boundary + 1).Should().BeTrue();

        Observe(steps);

        steps[StatusStep.Parts.ToList().IndexOf(IStatus.WebEnginePage)].Proven.Should().BeTrue();
    });

    [Fact]
    public void AnUpLeftFromTheEarlierAttempt_DoesNotProveTheNewOne() => Run((status, coordinator, steps) =>
    {
        AllUp(status, steps);
        _ = coordinator.BeginAttempt(CancellationToken.None);
        Observe(steps);

        coordinator.ArmBoundary(Boundary, OnScreenAnimation.Drawn).TryCommit(Boundary, Boundary + 1).Should().BeFalse("an Up reported for the earlier process or page proves nothing about the new attempt's");
    });

    [Fact]
    public void AnUpLeftFromTheEarlierAttempt_ProvesTheNewOneOnceItsPartWasReadNotUpAndUpAgain() => Run((status, coordinator, steps) =>
    {
        AllUp(status, steps);
        _ = coordinator.BeginAttempt(CancellationToken.None);
        Observe(steps);
        foreach (string part in StatusStep.Parts)
        {
            status.Report(part, PartState.Down, "restarting for the new attempt");
        }

        Observe(steps);
        AllUp(status, steps);
        Observe(steps);

        steps.Should().OnlyContain(step => step.Proven, "each part was read Down, then Up, within the new attempt");
        coordinator.ArmBoundary(Boundary, OnScreenAnimation.Drawn).TryCommit(Boundary, Boundary + 1).Should().BeTrue();
    });

    private static void Run(Action<IStatus, StartupCoordinator, StatusStep[]> test)
    {
        IStatus status = RecordingStatus.Create(new StatusLog());
        StatusStep[] steps = [.. StatusStep.Parts.Select(part => new StatusStep(part))];

        // Registered, as production registers them, so each boundary's decision reads them.
        using TestLayer layer = TestLookup.Begin(Unfaked.Fail).Use(status).Use<TimeProvider>(new FakeTimeProvider())
            .Add<IStartupStep>(steps[0]).Add<IStartupStep>(steps[1]).Add<IStartupStep>(steps[2]);
        var coordinator = StartupCoordinator.Create(Guid.Empty, static _ => null);
        _ = coordinator.BeginAttempt(CancellationToken.None);
        test(status, coordinator, steps);
    }

    // The steps as production binds them, each to its source (fakes here).
    private static void RunBound(Action<IStatus, StartupCoordinator, StatusStep[], Bound> test)
    {
        IStatus status = RecordingStatus.Create(new StatusLog());
        var bound = new Bound();
        StatusStep[] steps =
        [
            new StatusStep(IStatus.WebEngineGraphics, bound.Graphics),
            new StatusStep(IStatus.WebServerApplication, bound.Server),
            new StatusStep(IStatus.WebEnginePage, bound.Page),
        ];

        using TestLayer layer = TestLookup.Begin(Unfaked.Fail).Use(status).Use<TimeProvider>(bound.Clock)
            .Add<IStartupStep>(steps[0]).Add<IStartupStep>(steps[1]).Add<IStartupStep>(steps[2]);
        var coordinator = StartupCoordinator.Create(Guid.Empty, static _ => null);
        bound.BegunAt = bound.Clock.GetTimestamp();
        _ = coordinator.BeginAttempt(CancellationToken.None);
        bound.Clock.Advance(TimeSpan.FromMilliseconds(1));
        test(status, coordinator, steps, bound);
    }

    private static void AllUp(IStatus status, StatusStep[] steps)
    {
        foreach (string part in StatusStep.Parts)
        {
            status.Report(part, PartState.Up, "up");
        }

        Observe(steps);
    }

    private static void Observe(StatusStep[] steps)
    {
        StatusWatch.Observe(steps);
    }

    /// <summary>A bound run's sources and clock.</summary>
    private sealed class Bound
    {
        internal FakeTimeProvider Clock { get; } = new();

        internal FakeEvidence Graphics { get; } = new("graphics");

        internal FakeEvidence Page { get; } = new("page");

        internal FakeEvidence Server { get; } = new("server");

        internal long BegunAt { get; set; }

        // The graphics seen drawing from a process, and the page checked, after the latest attempt began; then every part Up.
        internal void Prove(IStatus status, StatusStep[] steps, long process, long losses)
        {
            Clock.Advance(TimeSpan.FromMilliseconds(1));
            Graphics.Current = new StatusIdentity(process, losses, Clock.GetTimestamp());
            Page.Current = new StatusIdentity(2, 0, Clock.GetTimestamp());
            Server.Current = new StatusIdentity(2, 0, Clock.GetTimestamp());
            AllUp(status, steps);
        }
    }

    /// <summary>A status part's source: the test writes its evidence, and it keeps each moment a fresh observation was wanted after.</summary>
    private sealed class FakeEvidence(string name) : IStatusEvidence
    {
        public StatusIdentity? Current { get; set; }

        internal List<long> Wanted { get; } = [];

        public void WantFresh(long after) => Wanted.Add(after);

        public string Describe(StatusIdentity identity) => $"{name} {identity.Instance}/{identity.Generation}";
    }
}
