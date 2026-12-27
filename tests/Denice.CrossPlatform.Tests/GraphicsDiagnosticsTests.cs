// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Desktop.Browser;
using Denice.TestHelpers;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The web engine's graphics Diagnostics (<see cref="GraphicsDiagnostics"/>) over the existing owners, the graphics process's
/// reporter against an OS exit signal with no process behind it (<see cref="FakeProcessExits"/>) and the application page's
/// readiness as the browser's watch would give it: a crash arms its watch on the live announced process and asks the
/// existing request, and is refused without one; its wait is not completed by the readiness from before the crash, only by
/// that process's end and a readiness after it, and recognizes a recovery finished before it began; a wait without a crash
/// needs no failure; a repeated crash targets the process actually live; at its timeout the wait names the condition still
/// missing, and stopping it cancels it. The clock is fake.
/// </summary>
public sealed class GraphicsDiagnosticsTests
{
    private readonly StatusLog _status = new();
    private readonly FakeProcessExits _exits = new();
    private readonly RecordingConsole _console = new();
    private readonly FakeTimeProvider _clock = new();

    [Fact]
    public async Task ACrash_AsksTheExistingRequest_AndItsWait_IsNotCompletedByTheReadinessFromBeforeIt_ButByTheProcesssEndAndAReadinessAfter()
    {
        using TestLayer t = Begin();
        Task first = Reporter().Announced(41);
        Page().Changed(3);
        Page().Ready(3, _clock.GetTimestamp());

        RecoveryWatch watch = Diagnostics().Crash(CancellationToken.None);
        Assert.True(ServiceLookup.Get<GraphicsCrashRequests>().Take(), "the crash asks the existing request");
        Task<RecoveryEvidence> wait = Diagnostics().WaitAsync(watch, TimeSpan.FromSeconds(30), CancellationToken.None);
        Never(wait, "the page was ready before the crash");

        _clock.Advance(TimeSpan.FromSeconds(1));
        _exits.Exit(41, 139);
        await first;
        long failedAt = Reporter().LostAt(1)!.Value;
        Never(wait, "the browser has not yet taken in the loss: its readiness is from before it");

        Page().Lost();
        Task second = Reporter().Announced(42);
        _clock.Advance(TimeSpan.FromSeconds(2));
        long readyAt = _clock.GetTimestamp();
        Page().Ready(3, readyAt);

        Assert.Equal(new RecoveryEvidence(IStatus.WebEngineGraphics, failedAt, readyAt, 3), await Within(wait));
        watch.Dispose();
        _exits.Exit(42, 0);
        await second;
    }

    [Fact]
    public async Task ARecoveryFinishedBeforeTheWait_IsRecognized()
    {
        using TestLayer t = Begin();
        Task first = Reporter().Announced(41);
        Page().Changed(3);
        using RecoveryWatch watch = Diagnostics().Crash(CancellationToken.None);
        _exits.Exit(41, 139);
        await first;
        Task second = Reporter().Announced(42);
        _clock.Advance(TimeSpan.FromSeconds(1));
        long readyAt = _clock.GetTimestamp();
        Page().Ready(3, readyAt);

        RecoveryEvidence evidence = await Within(Diagnostics().WaitAsync(watch, TimeSpan.FromSeconds(30), CancellationToken.None));

        Assert.Equal(new RecoveryEvidence(IStatus.WebEngineGraphics, Reporter().LostAt(1), readyAt, 3), evidence);
        _exits.Exit(42, 0);
        await second;
    }

    [Fact]
    public async Task AWaitWithoutACrash_NeedsNoFailure_AndCompletesOnceThePageShownIsReady()
    {
        using TestLayer t = Begin();
        Task first = Reporter().Announced(41);
        Page().Changed(5);

        Task<RecoveryEvidence> wait = Diagnostics().WaitAsync(null, TimeSpan.FromSeconds(30), CancellationToken.None);
        Never(wait, "the page is not ready yet");
        long readyAt = _clock.GetTimestamp();
        Page().Ready(5, readyAt);

        Assert.Equal(new RecoveryEvidence(IStatus.WebEngineGraphics, null, readyAt, 5), await Within(wait));
        _exits.Exit(41, 0);
        await first;
    }

    [Fact]
    public async Task ARepeatedCrash_TargetsTheProcessActuallyLive_AndItsWaitNeedsThatProcesssEnd()
    {
        using TestLayer t = Begin();
        Task first = Reporter().Announced(41);
        Page().Changed(3);
        using RecoveryWatch earlier = Diagnostics().Crash(CancellationToken.None);
        _exits.Exit(41, 139);
        await first;
        Page().Lost();
        Task second = Reporter().Announced(42);
        _clock.Advance(TimeSpan.FromSeconds(1));
        Page().Ready(3, _clock.GetTimestamp());

        RecoveryWatch later = Diagnostics().Crash(CancellationToken.None);
        Task<RecoveryEvidence> wait = Diagnostics().WaitAsync(later, TimeSpan.FromSeconds(30), CancellationToken.None);
        Never(wait, "process 42 has not ended");
        _clock.Advance(TimeSpan.FromSeconds(1));
        _exits.Exit(42, 139);
        await second;
        Page().Lost();
        Task third = Reporter().Announced(43);
        _clock.Advance(TimeSpan.FromSeconds(1));
        long readyAt = _clock.GetTimestamp();
        Page().Ready(3, readyAt);

        Assert.Equal(new RecoveryEvidence(IStatus.WebEngineGraphics, Reporter().LostAt(2), readyAt, 3), await Within(wait));
        later.Dispose();
        _exits.Exit(43, 0);
        await third;
    }

    [Fact]
    public void ACrashWithNoLiveGraphicsProcess_IsRefusedByName_AndAsksNothing()
    {
        using TestLayer t = Begin();

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => Diagnostics().Crash(CancellationToken.None).Dispose());

        Assert.Equal("There is no live graphics process of the web engine to fail.", refused.Message);
        Assert.False(ServiceLookup.Get<GraphicsCrashRequests>().Take());
    }

    [Theory]
    [InlineData(false, false, "the loss of gpu process 41 it asked to fail")]
    [InlineData(true, false, "a live graphics process")]
    [InlineData(true, true, "the input-check reply of page revision 3")]
    public async Task AWaitThatReachesItsTimeout_NamesTheConditionStillMissing(bool ended, bool replaced, string missing)
    {
        using TestLayer t = Begin();
        Task first = Reporter().Announced(41);
        Page().Changed(3);
        Page().Needs("the input-check reply of page revision 3");
        RecoveryWatch watch = Diagnostics().Crash(CancellationToken.None);
        if (ended)
        {
            _exits.Exit(41, 139);
            await first;
        }

        Task? second = replaced ? Reporter().Announced(42) : null;

        Task<RecoveryEvidence> wait = Diagnostics().WaitAsync(watch, TimeSpan.FromSeconds(5), CancellationToken.None);
        _clock.Advance(TimeSpan.FromSeconds(4.9));
        Never(wait, "its timeout has not passed");
        _clock.Advance(TimeSpan.FromSeconds(0.1));

        TimeoutException late = await Assert.ThrowsAsync<TimeoutException>(() => Within(wait));
        Assert.Equal(missing, late.Message);
        watch.Dispose();
        _exits.Exit(ended ? 42 : 41, 0);
        await (second ?? first);
    }

    [Fact]
    public async Task AStoppedWait_IsCancelled_NotTimedOut()
    {
        using TestLayer t = Begin();
        Task first = Reporter().Announced(41);
        RecoveryWatch watch = Diagnostics().Crash(CancellationToken.None);
        using var stopping = new CancellationTokenSource();

        Task<RecoveryEvidence> wait = Diagnostics().WaitAsync(watch, TimeSpan.FromSeconds(30), stopping.Token);
        await stopping.CancelAsync();

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Within(wait));
        watch.Dispose();
        _exits.Exit(41, 0);
        await first;
    }

    private static IGraphicsDiagnostics Diagnostics() => ServiceLookup.Get<IGraphicsDiagnostics>();

    private static GraphicsProcessReporter Reporter() => ServiceLookup.Get<GraphicsProcessReporter>();

    private static ApplicationPageWatch Page() => ServiceLookup.Get<ApplicationPageWatch>();

    // Gives the thread pool time to do what it must not: the wait stays open.
    private static void Never(Task wait, string because) =>
        Assert.False(SpinWait.SpinUntil(() => wait.IsCompleted, TimeSpan.FromMilliseconds(100)), because);

    // The wait's result, once it has ended (on the thread pool, as the page and the reporter complete it).
    private static async Task<RecoveryEvidence> Within(Task<RecoveryEvidence> wait)
    {
        Assert.True(SpinWait.SpinUntil(() => wait.IsCompleted, TimeSpan.FromSeconds(10)));
        return await wait.ConfigureAwait(false);
    }

    private TestLayer Begin() => TestLookup.Begin(Unfaked.Fail)
        .Shared<IGraphicsCrashTrigger>(_ => new GraphicsCrashTrigger())
        .Shared<IGraphicsDiagnostics>(_ => new GraphicsDiagnostics())
        .Use(RecordingStatus.Create(_status))
        .Use<IProcessExits>(_exits)
        .Use(_console.Console)
        .Use<TimeProvider>(_clock)
        .Use(TestRunClock.Create(_clock))
        .Shared(_ => new GraphicsCrashRequests())
        .Shared(_ => new GraphicsLosses())
        .Shared(_ => new GraphicsProcessReporter())
        .Shared(_ => new ApplicationPageWatch());
}
