// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Concurrent;
using System.Globalization;
using System.Threading.Channels;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Engine;
using Denice.TestHelpers;
using FluentAssertions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Denice.Tests;

/// <summary>The application supervisor: one attempt at a time, back-off, probing, restart and stop.</summary>
public sealed class ApplicationSupervisorTests : IAsyncLifetime
{
    private const bool Missed = false;
    private const bool Answered = true;
    private const string Stopped = "The DENICE server stopped. Restarting it.";
    private const string StoppedAnswering = "The DENICE server stopped answering. Restarting it.";
    private static readonly TimeSpan Step = TimeSpan.FromMilliseconds(50);
    private static readonly TimeSpan ProbeInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan FirstRetry = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan TenSecondLimit = TimeSpan.FromSeconds(10);
    private readonly FakeTimeProvider _clock = new();
    private readonly FakeApplicationHost _host = FakeApplicationHost.Create();
    private readonly List<TestLayer> _layers = [];
    private readonly TestApplicationObserver _observer = TestApplicationObserver.Create();
    private readonly RecordingConsole _console = new();

    /// <inheritdoc />
    public Task InitializeAsync() => Task.CompletedTask;

    /// <inheritdoc />
    public async Task DisposeAsync()
    {
        await _host.DisposeAsync().ConfigureAwait(false);
        for (int index = _layers.Count - 1; index >= 0; index--)
        {
            _layers[index].Dispose();
        }
    }

    [Fact]
    public async Task FailedStartsRetryWithTheApprovedBackOff()
    {
        for (int index = 0; index < 7; index++)
        {
            _host.Fails("busy");
        }

        // The supervisor's own timer requests are read directly, so the result does not depend on worker scheduling.
        var timers = Channel.CreateUnbounded<TimeSpan>();
        IApplicationSession session = Supervise(ObservedClock.Create(_clock, timers.Writer), null);
        session.Start();
        var backoff = new List<TimeSpan>();
        while (backoff.Count < 6)
        {
            // A supervisor that ended early fails the test instead of leaving the read waiting.
            Task<TimeSpan> next = timers.Reader.ReadAsync().AsTask();
            (await Task.WhenAny(next, session.Stopped)).Should().BeSameAs(next);
            TimeSpan due = await next;
            if (due != TimeSpan.FromSeconds(10))
            {
                // The ten-second timers are the per-attempt start limits; every other timer is a retry delay.
                backoff.Add(due);
                _clock.Advance(due);
            }
        }

        session.RequestStop();
        backoff.Should().Equal(
            TimeSpan.FromMilliseconds(250), TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
        session.State.Address.Should().BeNull();
        session.State.Error.Should().Contain("busy");
    }

    [Fact]
    public void DelayedReadinessPublishesTheAddressAndReportsIt()
    {
        _host.Fails("not yet");
        _ = _host.Serves(5001);

        // The callback runs on the worker after the ready state is published, so the test waits for the callback itself.
        var ready = new ConcurrentQueue<Uri>();
        IApplicationSession session = Supervise(_clock, ready.Enqueue);
        session.Start();
        Until(() => !ready.IsEmpty);
        session.State.Address.Should().Be(new Uri("http://127.0.0.1:5001/"));
        session.State.Error.Should().BeNull();
        ready.Should().Equal(new Uri("http://127.0.0.1:5001/"));
        session.RequestStop();
        Until(() => session.Stopped.IsCompleted);
    }

    [Fact]
    public void AStoppedServerIsPublishedUnavailableTornDownAndReplaced()
    {
        FakeRunningApplication first = _host.Serves(5002);
        _ = _host.Serves(5003);
        IApplicationSession session = Supervise(_clock, null);
        session.Start();
        Until(() => session.State.Address is not null);
        long firstReady = session.State.Revision;
        first.Stop();
        Until(() => session.State.Address is null);
        session.State.Error.Should().Contain("stopped");
        Until(() => session.State.Address?.Port == 5003);
        first.Disposed.Should().BeTrue();
        session.State.Revision.Should().BeGreaterThan(firstReady + 1);
        session.RequestStop();
    }

    [Fact]
    public void ARestartAtTheSameAddressHasANewRevision()
    {
        FakeRunningApplication first = _host.Serves(5004);
        _ = _host.Serves(5004);
        IApplicationSession session = Supervise(_clock, null);
        session.Start();
        Until(() => session.State.Address is not null);
        ApplicationPageState before = session.State;
        first.StopAnswering();
        Until(() => session.State.Address is not null && session.State.Revision > before.Revision + 1);
        session.State.Address.Should().Be(before.Address);
        session.RequestStop();
    }

    [Fact]
    public void StoppingDuringRetryEndsWithoutAnotherAttemptOrReadyState()
    {
        _host.Fails("busy");
        _ = _host.Serves(5005);
        IApplicationSession session = Supervise(_clock, null);
        session.Start();
        Until(() => _host.Started == 1 && session.State.Error is not null);
        session.RequestStop();
        Until(() => session.Stopped.IsCompleted);
        _clock.Advance(TimeSpan.FromSeconds(30));
        _host.Started.Should().Be(1);
        session.State.Address.Should().BeNull();
        session.Stopped.IsCompletedSuccessfully.Should().BeTrue();
    }

    [Fact]
    public void StoppingDuringAStartCancelsIt()
    {
        _host.Hangs();
        IApplicationSession session = Supervise(_clock, null);
        session.Start();
        Until(() => _host.Started == 1);
        session.RequestStop();
        Until(() => session.Stopped.IsCompleted);
        session.Stopped.IsCompletedSuccessfully.Should().BeTrue();
        session.State.Address.Should().BeNull();
    }

    [Fact]
    public void AStartThatTakesLongerThanTenSecondsIsRetried()
    {
        _host.Hangs();
        _ = _host.Serves(5006);
        IApplicationSession session = Supervise(_clock, null);
        session.Start();
        Until(() => session.State.Address is not null);
        _host.Started.Should().Be(2);
        session.RequestStop();
    }

    [Fact]
    public void StopBeforeStartCompletesAndLaterStartDoesNothing()
    {
        IApplicationSession session = Supervise(_clock, null);
        session.RequestStop();
        session.RequestStop();
        session.Stopped.IsCompletedSuccessfully.Should().BeTrue();
        session.Start();
        _clock.Advance(TimeSpan.FromSeconds(5));
        _host.Started.Should().Be(0);
        session.StartupPage.Scheme.Should().Be("data");
    }

    [Fact]
    public void AServerThatCannotStopEndsTheSessionWithoutASecondServer()
    {
        FakeRunningApplication stuck = _host.Serves(5007, teardownHangs: true);
        _ = _host.Serves(5008);
        IApplicationSession session = Supervise(_clock, null);
        session.Start();
        Until(() => session.State.Address is not null);
        stuck.Stop();
        Until(() => session.Stopped.IsCompleted);
        session.Stopped.IsFaulted.Should().BeTrue();
        session.Stopped.Exception!.InnerException.Should().BeOfType<TimeoutException>();
        _host.Started.Should().Be(1);
        session.State.Error.Should().Contain("did not stop");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task FewerMissedProbesInARowThanTheLimitKeepTheServer(int misses)
    {
        Watched watched = await WatchAsync(5010, Enumerable.Repeat(Missed, misses).ToArray());

        (await watched.NextTimerAsync()).Should().Be(ProbeInterval, "the server is still watched, not replaced");
        watched.Notes.Should().Equal(Enumerable.Range(1, misses).Select(count => MissedNote(5010, count)));
        watched.ShouldStillServe();
        watched.Session.RequestStop();
    }

    [Fact]
    public async Task MissedProbesUpToTheLimitInARowReplaceTheServer()
    {
        Watched watched = await WatchAsync(5011, Enumerable.Repeat(Missed, ApplicationSupervisor.MissedProbeLimit).ToArray());
        _ = _host.Serves(5012);

        (await watched.NextTimerAsync()).Should().Be(FirstRetry, "the server is replaced after the third missed probe");
        watched.Notes.Should().Equal(MissedNote(5011, 1), MissedNote(5011, 2), MissedNote(5011, 3));
        watched.ShouldBeReplacing(StoppedAnswering);
        _clock.Advance(FirstRetry);
        (await watched.NextReadyAsync()).Port.Should().Be(5012);
        _host.Started.Should().Be(2);
        watched.Session.RequestStop();
    }

    [Fact]
    public async Task AnAnsweredProbeResetsTheMissedCount()
    {
        Watched watched = await WatchAsync(5013, Missed, Missed, Answered, Missed, Missed);

        (await watched.NextTimerAsync()).Should().Be(ProbeInterval, "no three probes in a row were missed");
        watched.Notes.Should().Equal(MissedNote(5013, 1), MissedNote(5013, 2), MissedNote(5013, 1), MissedNote(5013, 2));
        watched.ShouldStillServe();
        watched.Session.RequestStop();
    }

    [Fact]
    public async Task AServerThatStopsIsReplacedAtTheNextCheckWithoutWaitingForMissedProbes()
    {
        Watched watched = await WatchAsync(5014, Missed);
        _ = _host.Serves(5015);
        (await watched.NextTimerAsync()).Should().Be(ProbeInterval);
        watched.Server.Stop();
        _clock.Advance(ProbeInterval);

        (await watched.NextTimerAsync()).Should().Be(FirstRetry, "a stopped server is replaced at the first check that sees it");
        watched.Notes.Should().Equal(MissedNote(5014, 1));
        watched.ShouldBeReplacing(Stopped);
        _clock.Advance(FirstRetry);
        (await watched.NextReadyAsync()).Port.Should().Be(5015);
        watched.Session.RequestStop();
    }

    [Fact]
    public void EachReadyAttemptIsObservedWithItsPublishedRevision_AndDetachedBeforeItsTeardown()
    {
        FakeRunningApplication first = _host.Serves(5020);
        _ = _host.Serves(5021);
        IApplicationSession session = Supervise(_clock, null);
        session.Start();
        Until(() => session.State.Address is not null);
        long firstRevision = session.State.Revision;
        first.RequestFailure();
        Until(() => session.State.Address?.Port == 5021);
        long secondRevision = session.State.Revision;
        session.RequestStop();
        Until(() => session.Stopped.IsCompleted);

        _observer.Events.Should().Equal(
            string.Create(CultureInfo.InvariantCulture, $"observe 5020 revision {firstRevision}"),
            "detach 5020 torn-down=False",
            string.Create(CultureInfo.InvariantCulture, $"observe 5021 revision {secondRevision}"),
            "detach 5021 torn-down=False");
        first.FailuresRequested.Should().Be(1);
        first.Disposed.Should().BeTrue("the supervisor tears down the failed host and replaces it");
    }

    [Fact]
    public void AFailedStartIsTheWebServerDown()
    {
        _host.Fails("busy");
        IApplicationSession session = Supervise(_clock, null);
        session.Start();
        Until(() => _host.Started == 1 && session.State.Error is not null);

        ServiceLookup.Get<IStatus>().Read(IStatus.WebServerApplication).Value.Should().Be(PartState.Down);
        StatusLines().Should().Equal("status part=webserver.application state=down reason=\"The DENICE server could not start: busy\"");
        session.RequestStop();
    }

    [Fact]
    public async Task MissedProbesUpToTheLimitAreTheWebServerDown()
    {
        Watched watched = await WatchAsync(5022, Enumerable.Repeat(Missed, ApplicationSupervisor.MissedProbeLimit).ToArray());
        _ = _host.Serves(5023);

        (await watched.NextTimerAsync()).Should().Be(FirstRetry);
        StatusLines().Should().Equal($"status part=webserver.application state=down reason=\"{StoppedAnswering}\"");
        watched.Session.RequestStop();
    }

    [Fact]
    public void DeniceClosing_IsNotTheWebServerDown()
    {
        _ = _host.Serves(5024);
        IApplicationSession session = Supervise(_clock, null);
        session.Start();
        Until(() => session.State.Address is not null);

        session.RequestStop();
        Until(() => session.Stopped.IsCompleted);

        StatusLines().Should().BeEmpty();
        ServiceLookup.Get<IStatus>().Read(IStatus.WebServerApplication).State.Should().Be(MachineFactState.Unknown);
    }

    private static string MissedNote(int port, int count) => string.Create(
        CultureInfo.InvariantCulture,
        $"The DENICE server at http://127.0.0.1:{port}/ missed a health check ({count} of {ApplicationSupervisor.MissedProbeLimit} in a row before it is restarted).");

    // The status lines, without their times.
    private string[] StatusLines() =>
        [.. _console.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(line => line.StartsWith("status part=", StringComparison.Ordinal))
            .Select(line => line[..line.LastIndexOf(" ms=", StringComparison.Ordinal)])];

    // Begins the test's layer, which ends once the servers are released (see DisposeAsync): the real services, with the
    // given clock and the fake host, and starts a supervisor on it.
    private IApplicationSession Supervise(TimeProvider clock, Action<Uri>? ready, Action<string>? note = null)
    {
        // The status door and the web server's Diagnostics are this test's own, so its reports reach no other test.
        TestLayer layer = TestLookup.Begin(Unfaked.Production).Use(clock).Use<IApplicationHost>(_host)
            .Use<IApplicationDiagnosticsOwner>(_observer).Use(_console.Console);
        _layers.Add(layer.Use<IStatus>(new PartStatus()));
        return ServiceLookup.Get<ApplicationSessionMaker>()(ready, note);
    }

    /// <summary>
    /// Starts a session whose first server answers the scripted probes once it is watched, and advances fake time by
    /// exactly one probe interval per scripted probe, reading the supervisor's own timer requests.
    /// </summary>
    private async Task<Watched> WatchAsync(int port, params bool[] answers)
    {
        FakeRunningApplication server = _host.Serves(port);
        var watched = new Watched(this, server);
        await watched.NextReadyAsync().ConfigureAwait(false);

        // The ready callback runs before the first probe interval starts, so every scripted answer goes to a watch probe.
        server.Answers(answers);
        for (int probe = 0; probe < answers.Length; probe++)
        {
            (await watched.NextTimerAsync().ConfigureAwait(false)).Should().Be(ProbeInterval);
            _clock.Advance(ProbeInterval);
        }

        return watched;
    }

    /// <summary>Advances fake time in small steps, letting the worker run between steps, until the condition holds.</summary>
    private void Until(Func<bool> condition)
    {
        for (int step = 0; step < 4000; step++)
        {
            if (SpinWait.SpinUntil(condition, 2))
            {
                return;
            }

            _clock.Advance(Step);
        }

        throw new TimeoutException("The supervisor did not reach the expected state.");
    }

    /// <summary>A started session, its first server, and what the supervisor reported: timers, ready addresses and missed-probe notes.</summary>
    private sealed class Watched
    {
        private readonly ApplicationSupervisorTests _test;
        private readonly Channel<TimeSpan> _timers = Channel.CreateUnbounded<TimeSpan>();
        private readonly Channel<Uri> _ready = Channel.CreateUnbounded<Uri>();
        private readonly ConcurrentQueue<string> _notes = new();

        internal Watched(ApplicationSupervisorTests test, FakeRunningApplication server)
        {
            _test = test;
            Server = server;
            Session = test.Supervise(ObservedClock.Create(test._clock, _timers.Writer), address => _ready.Writer.TryWrite(address), _notes.Enqueue);
            Session.Start();
        }

        internal IApplicationSession Session { get; }

        internal FakeRunningApplication Server { get; }

        internal IReadOnlyList<string> Notes => [.. _notes];

        internal Task<Uri> NextReadyAsync() => WhileSupervisingAsync(_ready.Reader.ReadAsync().AsTask());

        /// <summary>Reads the supervisor's next timer request; only the ten-second start and teardown limits are skipped.</summary>
        internal async Task<TimeSpan> NextTimerAsync()
        {
            while (true)
            {
                TimeSpan due = await WhileSupervisingAsync(_timers.Reader.ReadAsync().AsTask()).ConfigureAwait(false);
                if (due != TenSecondLimit)
                {
                    return due;
                }
            }
        }

        internal void ShouldStillServe()
        {
            _test._host.Started.Should().Be(1);
            Session.State.Address.Should().Be(Server.Address);
            Session.State.Error.Should().BeNull();
            Server.Disposed.Should().BeFalse();
        }

        internal void ShouldBeReplacing(string error)
        {
            Session.State.Address.Should().BeNull();
            Session.State.Error.Should().Be(error);
            Server.Disposed.Should().BeTrue();
        }

        /// <summary>Waits for <paramref name="next"/>, failing at once if the supervisor ends first.</summary>
        private async Task<T> WhileSupervisingAsync<T>(Task<T> next)
        {
            Task first = await Task.WhenAny(next, Session.Stopped).ConfigureAwait(false);
            first.Should().BeSameAs(next, "the supervisor ended early: {0}", Session.Stopped.Exception);
            return await next.ConfigureAwait(false);
        }
    }
}
