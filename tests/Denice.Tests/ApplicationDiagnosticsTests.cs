// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Engine;
using Denice.TestHelpers;
using FluentAssertions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Denice.Tests;

/// <summary>
/// The web server's Diagnostics reporting side (<see cref="ApplicationDiagnostics"/>) over an attempt the supervisor hands
/// it: <c>webserver.application</c> Down at the exact moment the observed host stops, never for a host stopped after its
/// attempt was detached (DENICE's own teardown); Up only once the host is live and its page is ready, never on health
/// alone, never for a host that already failed; both moments logged with the attempt, the page revision and the
/// timestamp. Its public side (<see cref="IApplicationDiagnostics"/>), the same object: a crash asks only the live host to
/// fail and is refused by name without one; its wait completes only on the watched host's loss and a replacement whose page
/// is ready, never on an Up from before the crash, recognizes a recovery finished before it began, follows a replacement
/// that failed again, needs no failure without a crash, names the condition still missing at its timeout, and is cancelled
/// when stopped; a repeated crash targets the host actually live; a watch's disposal releases only the observation. The
/// status door is a fresh real one; the page's readiness is the test's.
/// </summary>
public sealed class ApplicationDiagnosticsTests : IDisposable
{
    private readonly TestLayer _registered = TestLookup.Begin(Unfaked.Fail).Register(Engine.Registration.Register);
    private readonly FakeTimeProvider _clock = new();
    private readonly RecordingConsole _console = new();
    private readonly TestPages _browser = new();

    /// <inheritdoc />
    public void Dispose() => _registered.Dispose();

    [Fact]
    public async Task AnObservedHostIsUp_OnlyOnceItsPageIsReady_AndTheReadyLineCarriesTheAttemptRevisionAndTimestamp()
    {
        using TestLayer t = Layer();
        FakeRunningApplication host = FakeRunningApplication.Create(5101, teardownHangs: false);
        using IDisposable observed = Owner().Observe(host, 7);
        Until(() => _browser.Asked.Count == 1);
        _browser.Asked.Should().Equal(7);
        StatusLines().Should().BeEmpty("health alone is not Up");

        long readyAt = _clock.GetTimestamp();
        _browser.Ready(7, readyAt);
        Until(() => StatusLines().Length == 1);

        StatusLines().Should().Equal("status part=webserver.application state=up reason=\"attempt 1 serves page revision 7, and the page is ready\"");
        Lines("webserver.application ready").Should().Equal($"webserver.application ready attempt=1 revision=7 timestamp={readyAt}");
        await host.DisposeAsync();
    }

    [Fact]
    public async Task AnObservedHostThatStops_IsDownAtTheMomentItStops_WithItsAttemptAndRevision()
    {
        using TestLayer t = Layer();
        FakeRunningApplication host = FakeRunningApplication.Create(5102, teardownHangs: false);
        using IDisposable observed = Owner().Observe(host, 3);
        _clock.Advance(TimeSpan.FromSeconds(2));
        long failedAt = _clock.GetTimestamp();

        host.RequestFailure();

        StatusLines().Should().Equal("status part=webserver.application state=down reason=\"the web-server host of attempt 1 stopped\"");
        Lines("webserver.application failed").Should().Equal($"webserver.application failed attempt=1 revision=3 timestamp={failedAt}");
        await host.DisposeAsync();
    }

    [Fact]
    public async Task AHostAlreadyStoppingWhenObserved_IsDownAtOnce()
    {
        using TestLayer t = Layer();
        FakeRunningApplication host = FakeRunningApplication.Create(5103, teardownHangs: false);
        host.Stop();

        using IDisposable observed = Owner().Observe(host, 2);

        ServiceLookup.Get<IStatus>().Read(IStatus.WebServerApplication).Value.Should().Be(PartState.Down);
        await host.DisposeAsync();
    }

    [Fact]
    public async Task AHostStoppedAfterItsAttemptIsDetached_IsTheSupervisorsTeardown_NotAFailure()
    {
        using TestLayer t = Layer();
        FakeRunningApplication host = FakeRunningApplication.Create(5104, teardownHangs: false);
        IDisposable observed = Owner().Observe(host, 4);
        Until(() => _browser.Asked.Count == 1);

        observed.Dispose();
        host.Stop();

        StatusLines().Should().BeEmpty();
        Until(() => _browser.Stopped == 1);
        _browser.Ready(4, _clock.GetTimestamp());
        Never(() => WebServer() is not null, "a detached attempt's page wait ended with it");
        host.Disposed.Should().BeFalse("the supervisor owns and disposes the host");
        await host.DisposeAsync();
    }

    [Fact]
    public async Task APageReadyAfterItsHostFailed_DoesNotMakeTheWebServerUp()
    {
        using TestLayer t = Layer();
        FakeRunningApplication host = FakeRunningApplication.Create(5105, teardownHangs: false);
        using IDisposable observed = Owner().Observe(host, 5);
        Until(() => _browser.Asked.Count == 1);
        host.RequestFailure();

        _browser.Ready(5, _clock.GetTimestamp());
        Never(() => WebServer() == PartState.Up, "a host that failed is not Up when its page is ready");

        StatusLines().Should().Equal("status part=webserver.application state=down reason=\"the web-server host of attempt 1 stopped\"");
        await host.DisposeAsync();
    }

    [Fact]
    public async Task EachObservedAttempt_HasItsOwnNumber_AndItsOwnRevision()
    {
        using TestLayer t = Layer();
        FakeRunningApplication first = FakeRunningApplication.Create(5106, teardownHangs: false);
        FakeRunningApplication second = FakeRunningApplication.Create(5107, teardownHangs: false);
        using (Owner().Observe(first, 2))
        {
            first.RequestFailure();
        }

        using IDisposable observed = Owner().Observe(second, 4);
        _browser.Ready(4, _clock.GetTimestamp());
        Until(() => StatusLines().Length == 2);

        StatusLines().Should().Equal(
            "status part=webserver.application state=down reason=\"the web-server host of attempt 1 stopped\"",
            "status part=webserver.application state=up reason=\"attempt 2 serves page revision 4, and the page is ready\"");
        await first.DisposeAsync();
        await second.DisposeAsync();
    }

    [Fact]
    public void TheWebServersDiagnostics_IsOneObject_UnderItsPublicAndItsEngineOnlyInterface()
    {
        using TestLayer t = Layer();

        ServiceLookup.Get<IApplicationDiagnostics>().Should().BeSameAs(Owner());
    }

    [Fact]
    public async Task ACrash_AsksTheLiveHostToFail_AndItsWait_IsNotCompletedByThePreCrashUp_ButByTheReplacementsReadyPage()
    {
        using TestLayer t = Layer();
        FakeRunningApplication first = FakeRunningApplication.Create(5201, teardownHangs: false);
        IDisposable firstObserved = Owner().Observe(first, 2);
        _browser.Ready(2, _clock.GetTimestamp());
        Until(() => WebServer() == PartState.Up);
        _clock.Advance(TimeSpan.FromSeconds(1));
        long failedAt = _clock.GetTimestamp();

        using RecoveryWatch watch = Diagnostics().Crash(CancellationToken.None);
        first.FailuresRequested.Should().Be(1, "the crash returns once the live host's failure is requested");
        Task<RecoveryEvidence> wait = Diagnostics().WaitAsync(watch, TimeSpan.FromSeconds(30), CancellationToken.None);
        Never(() => wait.IsCompleted, "the Up from before the crash is not its recovery");

        // The supervisor tears the failed attempt down and starts its replacement: the watch outlives the attempt.
        firstObserved.Dispose();
        FakeRunningApplication second = FakeRunningApplication.Create(5202, teardownHangs: false);
        using IDisposable secondObserved = Owner().Observe(second, 4);
        Never(() => wait.IsCompleted, "the replacement's health alone is not its recovery");
        _clock.Advance(TimeSpan.FromSeconds(2));
        long readyAt = _clock.GetTimestamp();
        _browser.Ready(4, readyAt);
        Until(() => wait.IsCompleted);

        (await wait).Should().Be(new RecoveryEvidence(IStatus.WebServerApplication, failedAt, readyAt, 4));
        first.Disposed.Should().BeFalse("neither the crash nor its watch disposes the host");
        await first.DisposeAsync();
        await second.DisposeAsync();
    }

    [Fact]
    public async Task ARecoveryFinishedBeforeTheWait_IsRecognized()
    {
        using TestLayer t = Layer();
        FakeRunningApplication first = FakeRunningApplication.Create(5203, teardownHangs: false);
        IDisposable firstObserved = Owner().Observe(first, 2);
        long failedAt = _clock.GetTimestamp();
        using RecoveryWatch watch = Diagnostics().Crash(CancellationToken.None);
        firstObserved.Dispose();
        FakeRunningApplication second = FakeRunningApplication.Create(5204, teardownHangs: false);
        using IDisposable secondObserved = Owner().Observe(second, 4);
        _clock.Advance(TimeSpan.FromSeconds(3));
        long readyAt = _clock.GetTimestamp();
        _browser.Ready(4, readyAt);
        Until(() => WebServer() == PartState.Up);

        Task<RecoveryEvidence> wait = Diagnostics().WaitAsync(watch, TimeSpan.FromSeconds(30), CancellationToken.None);
        Until(() => wait.IsCompleted);

        (await wait).Should().Be(new RecoveryEvidence(IStatus.WebServerApplication, failedAt, readyAt, 4));
        await first.DisposeAsync();
        await second.DisposeAsync();
    }

    [Fact]
    public async Task AReplacementThatFailedAgainBeforeTheWait_IsNotTheRecovery_TheWaitFollowsTheCurrentOne()
    {
        using TestLayer t = Layer();
        FakeRunningApplication first = FakeRunningApplication.Create(5205, teardownHangs: false);
        IDisposable firstObserved = Owner().Observe(first, 2);
        long failedAt = _clock.GetTimestamp();
        using RecoveryWatch watch = Diagnostics().Crash(CancellationToken.None);
        firstObserved.Dispose();
        FakeRunningApplication second = FakeRunningApplication.Create(5206, teardownHangs: false);
        IDisposable secondObserved = Owner().Observe(second, 4);
        _browser.Ready(4, _clock.GetTimestamp());
        Until(() => WebServer() == PartState.Up);
        second.Stop();

        Task<RecoveryEvidence> wait = Diagnostics().WaitAsync(watch, TimeSpan.FromSeconds(30), CancellationToken.None);
        Never(() => wait.IsCompleted, "the replacement failed again");
        secondObserved.Dispose();
        FakeRunningApplication third = FakeRunningApplication.Create(5207, teardownHangs: false);
        using IDisposable thirdObserved = Owner().Observe(third, 6);
        _clock.Advance(TimeSpan.FromSeconds(1));
        long readyAt = _clock.GetTimestamp();
        _browser.Ready(6, readyAt);
        Until(() => wait.IsCompleted);

        (await wait).Should().Be(new RecoveryEvidence(IStatus.WebServerApplication, failedAt, readyAt, 6));
        await first.DisposeAsync();
        await second.DisposeAsync();
        await third.DisposeAsync();
    }

    [Fact]
    public async Task AWaitWithoutACrash_CompletesOnceTheCurrentHostsPageIsReady_WithNoFailure()
    {
        using TestLayer t = Layer();
        FakeRunningApplication host = FakeRunningApplication.Create(5208, teardownHangs: false);
        using IDisposable observed = Owner().Observe(host, 3);

        Task<RecoveryEvidence> wait = Diagnostics().WaitAsync(null, TimeSpan.FromSeconds(30), CancellationToken.None);
        Never(() => wait.IsCompleted, "the page is not ready yet");
        long readyAt = _clock.GetTimestamp();
        _browser.Ready(3, readyAt);
        Until(() => wait.IsCompleted);

        (await wait).Should().Be(new RecoveryEvidence(IStatus.WebServerApplication, null, readyAt, 3));
        host.FailuresRequested.Should().Be(0);
        await host.DisposeAsync();
    }

    [Fact]
    public async Task ARepeatedCrash_ArmsItsOwnWatchOnTheHostActuallyLive_AndItsWaitNeedsThatHostsReplacement()
    {
        using TestLayer t = Layer();
        FakeRunningApplication first = FakeRunningApplication.Create(5209, teardownHangs: false);
        IDisposable firstObserved = Owner().Observe(first, 2);
        using RecoveryWatch earlier = Diagnostics().Crash(CancellationToken.None);
        firstObserved.Dispose();
        FakeRunningApplication second = FakeRunningApplication.Create(5210, teardownHangs: false);
        IDisposable secondObserved = Owner().Observe(second, 4);
        _browser.Ready(4, _clock.GetTimestamp());
        Until(() => WebServer() == PartState.Up);
        _clock.Advance(TimeSpan.FromSeconds(1));
        long failedAt = _clock.GetTimestamp();

        using RecoveryWatch later = Diagnostics().Crash(CancellationToken.None);
        Task<RecoveryEvidence> wait = Diagnostics().WaitAsync(later, TimeSpan.FromSeconds(30), CancellationToken.None);

        first.FailuresRequested.Should().Be(1);
        second.FailuresRequested.Should().Be(1);
        Never(() => wait.IsCompleted, "the page of the host it failed is no recovery");
        secondObserved.Dispose();
        FakeRunningApplication third = FakeRunningApplication.Create(5211, teardownHangs: false);
        using IDisposable thirdObserved = Owner().Observe(third, 6);
        long readyAt = _clock.GetTimestamp();
        _browser.Ready(6, readyAt);
        Until(() => wait.IsCompleted);

        (await wait).Should().Be(new RecoveryEvidence(IStatus.WebServerApplication, failedAt, readyAt, 6));
        await first.DisposeAsync();
        await second.DisposeAsync();
        await third.DisposeAsync();
    }

    [Fact]
    public async Task ACrashWithNoLiveHost_IsRefusedByName_AndAsksNothingToFail()
    {
        using TestLayer t = Layer();
        const string Refusal = "There is no active Denice web-server host to fail.";
        Action crash = () => Diagnostics().Crash(CancellationToken.None).Dispose();

        crash.Should().Throw<InvalidOperationException>().WithMessage(Refusal, "no attempt is observed");
        FakeRunningApplication host = FakeRunningApplication.Create(5212, teardownHangs: false);
        IDisposable observed = Owner().Observe(host, 2);
        host.Stop();
        crash.Should().Throw<InvalidOperationException>().WithMessage(Refusal, "its host already stopped");
        observed.Dispose();
        crash.Should().Throw<InvalidOperationException>().WithMessage(Refusal, "the supervisor detached its attempt");

        host.FailuresRequested.Should().Be(0);
        await host.DisposeAsync();
    }

    [Theory]
    [InlineData(true, false, "a replacement web-server host")]
    [InlineData(true, true, "the input-check reply of page revision 4")]
    [InlineData(false, false, "an active web-server host")]
    public async Task AWaitThatReachesItsTimeout_NamesTheConditionStillMissing(bool crash, bool replaced, string missing)
    {
        using TestLayer t = Layer();
        FakeRunningApplication first = FakeRunningApplication.Create(5213, teardownHangs: false);
        IDisposable firstObserved = Owner().Observe(first, 2);
        using RecoveryWatch? watch = crash ? Diagnostics().Crash(CancellationToken.None) : null;
        firstObserved.Dispose();
        FakeRunningApplication second = FakeRunningApplication.Create(5214, teardownHangs: false);
        using IDisposable? secondObserved = replaced ? Owner().Observe(second, 4) : null;

        Task<RecoveryEvidence> wait = Diagnostics().WaitAsync(watch, TimeSpan.FromSeconds(5), CancellationToken.None);
        _clock.Advance(TimeSpan.FromSeconds(4.9));
        Never(() => wait.IsCompleted, "its timeout has not passed");
        _clock.Advance(TimeSpan.FromSeconds(0.1));

        (await FluentActions.Awaiting(() => wait).Should().ThrowAsync<TimeoutException>()).Which.Message.Should().Be(missing);
        await first.DisposeAsync();
        await second.DisposeAsync();
    }

    [Fact]
    public async Task AStoppedWait_IsCancelled_NotTimedOut()
    {
        using TestLayer t = Layer();
        FakeRunningApplication host = FakeRunningApplication.Create(5215, teardownHangs: false);
        using IDisposable observed = Owner().Observe(host, 2);
        RecoveryWatch watch = Diagnostics().Crash(CancellationToken.None);
        using var stopping = new CancellationTokenSource();

        Task<RecoveryEvidence> wait = Diagnostics().WaitAsync(watch, TimeSpan.FromSeconds(30), stopping.Token);
        await stopping.CancelAsync();

        await FluentActions.Awaiting(() => wait).Should().ThrowAsync<OperationCanceledException>();
        watch.Dispose();
        await host.DisposeAsync();
    }

    [Fact]
    public async Task DisposingAWatch_ReleasesOnlyTheObservation_TheHostAndItsRecoveryGoOn()
    {
        using TestLayer t = Layer();
        FakeRunningApplication first = FakeRunningApplication.Create(5216, teardownHangs: false);
        IDisposable firstObserved = Owner().Observe(first, 2);
        RecoveryWatch watch = Diagnostics().Crash(CancellationToken.None);

        watch.Dispose();
        firstObserved.Dispose();
        FakeRunningApplication second = FakeRunningApplication.Create(5217, teardownHangs: false);
        using IDisposable secondObserved = Owner().Observe(second, 4);
        _browser.Ready(4, _clock.GetTimestamp());

        Until(() => WebServer() == PartState.Up);
        first.Disposed.Should().BeFalse("the supervisor owns and disposes the host");
        await first.DisposeAsync();
        await second.DisposeAsync();
    }

    private static IApplicationDiagnostics Diagnostics() => ServiceLookup.Get<IApplicationDiagnostics>();

    private static IApplicationDiagnosticsOwner Owner() => ServiceLookup.Get<IApplicationDiagnosticsOwner>();

    // The web server's state at the status door, or null before it reported.
    private static PartState? WebServer() =>
        ServiceLookup.Get<IStatus>().Read(IStatus.WebServerApplication) is { State: MachineFactState.Known } fact ? fact.Value : null;

    // Waits for work the observation does on the thread pool.
    private static void Until(Func<bool> condition)
    {
        SpinWait.SpinUntil(condition, TimeSpan.FromSeconds(10)).Should().BeTrue();
    }

    // Gives the thread pool time to do what it must not: the condition stays false.
    private static void Never(Func<bool> condition, string because) =>
        SpinWait.SpinUntil(condition, TimeSpan.FromMilliseconds(100)).Should().BeFalse(because);

    // The status lines, without their times.
    private string[] StatusLines() => Lines("status part=");

    // The output lines that start so, without their run-clock times.
    private string[] Lines(string start) =>
        [.. _console.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(line => line.StartsWith(start, StringComparison.Ordinal))
            .Select(line => line[..line.LastIndexOf(" ms=", StringComparison.Ordinal)])];

    private TestLayer Layer() =>
        TestLookup.Begin(Unfaked.Production)
            .Use(TestBrowserDiagnostics.Create(_browser))
            .Use<TimeProvider>(_clock)
            .Use(_console.Console);
}
