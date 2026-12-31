// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Desktop.Browser;
using Denice.Desktop.Startup;
using Denice.TestHelpers;
using FluentAssertions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The status steps bound to the real evidence sources production binds them to (<see cref="GraphicsEvidence"/>,
/// <see cref="ServerEvidence"/>, <see cref="PageEvidence"/>), over the real graphics process reporter, page watch and a
/// session snapshot: the boundary's decision, on the audio thread, allocates nothing reading them, and a server snapshot or
/// page that moved on since the proof withholds the commit.
/// </summary>
public sealed class BoundStatusStepTests
{
    private const long Boundary = 1_000_000;
    private static readonly Uri Address = new("http://127.0.0.1:5000/");
    private readonly StatusLog _status = new();
    private readonly FakeProcessExits _exits = new();
    private readonly RecordingConsole _console = new();
    private readonly FakeTimeProvider _clock = new();
    private ApplicationPageState _state = new(0, null, null);

    [Fact]
    public async Task EveryStepProvenByItsRealSource_LetsTheArmedBoundaryCommit()
    {
        await Proven((coordinator, steps) =>
        {
            steps.Should().OnlyContain(step => step.Proven);
            coordinator.ArmBoundary(Boundary, OnScreenAnimation.Drawn).TryCommit(Boundary, Boundary + 1).Should().BeTrue("every step was proven by its source's evidence from after the attempt began");
        });
    }

    [Fact]
    public async Task ANewerServerRevisionPublishedAfterTheProof_DoesNotWithholdTheCommit()
    {
        await Proven((coordinator, steps) =>
        {
            StartupCoordinator.Boundary boundary = coordinator.ArmBoundary(Boundary, OnScreenAnimation.Drawn);
            _state = new ApplicationPageState(5, Address, null);

            boundary.TryCommit(Boundary, Boundary + 1).Should().BeTrue("the server proved ready for this start; its later revisions are its status's");
        });
    }

    [Fact]
    public async Task AServerWithItsAddressWithdrawnAfterTheProof_DoesNotWithholdTheCommit()
    {
        await Proven((coordinator, steps) =>
        {
            StartupCoordinator.Boundary boundary = coordinator.ArmBoundary(Boundary, OnScreenAnimation.Drawn);
            _state = new ApplicationPageState(5, null, "The DENICE server stopped.");

            boundary.TryCommit(Boundary, Boundary + 1).Should().BeTrue("the server's later health belongs to its degraded status and recovery");
        });
    }

    [Fact]
    public async Task APageOfAnotherRevisionShownAfterTheProof_DoesNotWithholdTheCommit()
    {
        await Proven((coordinator, steps) =>
        {
            StartupCoordinator.Boundary boundary = coordinator.ArmBoundary(Boundary, OnScreenAnimation.Drawn);
            ApplicationPageWatch page = ServiceLookup.Get<ApplicationPageWatch>();
            page.Changed(5);
            page.Ready(5, _clock.GetTimestamp());

            boundary.TryCommit(Boundary, Boundary + 1).Should().BeTrue("the page proved ready for this start once");
        });
    }

    [Fact]
    public async Task AGraphicsProcessReplacedAfterTheProof_DoesNotWithholdTheCommit()
    {
        await Proven((coordinator, steps) =>
        {
            StartupCoordinator.Boundary boundary = coordinator.ArmBoundary(Boundary, OnScreenAnimation.Drawn);
            _ = ServiceLookup.Get<GraphicsProcessReporter>().Announced(42);

            // The new process ends 41 as a loss, reported Down at once: degraded status and recovery, not the start's.
            boundary.TryCommit(Boundary, Boundary + 1).Should().BeTrue("a later Down alone never holds the transition");
        });
    }

    // Every step proven by its real source's evidence from after the attempt began, then the test, then the process ends.
    private async Task Proven(Action<StartupCoordinator, StatusStep[]> test)
    {
        var server = new ServerEvidence();
        StatusStep[] steps =
        [
            new StatusStep(IStatus.WebEngineGraphics, new GraphicsEvidence()),
            new StatusStep(IStatus.WebServerApplication, server),
            new StatusStep(IStatus.WebEnginePage, new PageEvidence()),
        ];
        using TestLayer layer = TestLookup.Begin(Unfaked.Fail)
            .Use(RecordingStatus.Create(_status))
            .Use<IProcessExits>(_exits)
            .Use(_console.Console)
            .Use<TimeProvider>(_clock)
            .Use(TestRunClock.Create(_clock))
            .Shared(_ => new GraphicsLosses())
            .Shared(_ => new GraphicsProcessReporter())
            .Shared(_ => new ApplicationPageWatch())
            .Shared(_ => new DesktopRunSession())
            .Add<IStartupStep>(steps[0]).Add<IStartupStep>(steps[1]).Add<IStartupStep>(steps[2]);
        ServiceLookup.Get<DesktopRunSession>().Follow(SnapshotSession.Create(() => _state));
        GraphicsProcessReporter reporter = ServiceLookup.Get<GraphicsProcessReporter>();
        ApplicationPageWatch page = ServiceLookup.Get<ApplicationPageWatch>();
        Task watched = reporter.Announced(41);
        _state = new ApplicationPageState(4, Address, null);
        page.Changed(4);

        var coordinator = StartupCoordinator.Create(Guid.Empty, static _ => null);
        _ = coordinator.BeginAttempt(CancellationToken.None);
        _clock.Advance(TimeSpan.FromMilliseconds(1));
        reporter.Drew(41, _clock.GetTimestamp());
        page.Ready(4, _clock.GetTimestamp());
        foreach (string part in StatusStep.Parts)
        {
            ServiceLookup.Get<IStatus>().Report(part, PartState.Up, "up");
        }

        StatusWatch.Observe(steps);
        test(coordinator, steps);

        int running = reporter.Current;
        if (running != 0 && running != 41)
        {
            _exits.Exit(running, 0);
        }

        _exits.Exit(41, 0);
        await watched.ConfigureAwait(false);
    }
}
