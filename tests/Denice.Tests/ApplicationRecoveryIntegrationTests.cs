// Copyright (c) Denice.ai. All rights reserved.

using System.Net.WebSockets;
using System.Threading.Channels;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Engine;
using Denice.TestHelpers;
using FluentAssertions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Denice.Tests;

/// <summary>
/// The supervisor driving real loopback <see cref="ApplicationServer"/> attempts: a real server stopped underneath it is
/// replaced at a new revision that serves the session's attached endpoints again, a Diagnostics crash of the real host returns
/// once accepted and its wait completes only once the replacement's page is ready, and a stop during start, service or
/// retry leaves no server listening. Time advances
/// only by the delays the supervisor itself requests (<see cref="ObservedClock"/>).
/// </summary>
public sealed class ApplicationRecoveryIntegrationTests : IAsyncLifetime
{
    private static readonly TimeSpan TenSecondLimit = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ProbeInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan FirstRetry = TimeSpan.FromMilliseconds(250);
    private readonly FakeTimeProvider _clock = new();
    private readonly Channel<TimeSpan> _timers = Channel.CreateUnbounded<TimeSpan>();
    private readonly Channel<Uri> _ready = Channel.CreateUnbounded<Uri>();
    private readonly RealApplicationHost _host = RealApplicationHost.Create();
    private readonly TestLayer _registered = TestLookup.Begin(Unfaked.Fail).Register(Engine.Registration.Register);
    private readonly RecordingConsole _console = new();
    private readonly TestPages _pages = new();
    private IApplicationSession? _session;
    private TestLayer? _layer;

    /// <inheritdoc />
    public Task InitializeAsync() => Task.CompletedTask;

    /// <inheritdoc />
    public async Task DisposeAsync()
    {
        _session?.RequestStop();
        await _host.DisposeAsync().ConfigureAwait(false);
        _layer?.Dispose();
        _registered.Dispose();
    }

    [Fact]
    public async Task ARealServerStoppedUnderneathIsReplacedByANewRealServerAtANewRevision()
    {
        IApplicationSession session = StartSession();
        Uri first = await NextReadyAsync();
        long ready = session.State.Revision;
        (await AnswersHealthAsync(first)).Should().BeTrue();

        await StopFirstServerUnderneathAsync(first);
        session.State.Address.Should().BeNull();
        session.State.Error.Should().Be("The DENICE server stopped. Restarting it.");
        long unavailable = session.State.Revision;
        unavailable.Should().BeGreaterThan(ready);
        _host.Servers[0].DisposedBySupervisor.Should().BeTrue();

        _clock.Advance(FirstRetry);
        Uri second = await NextReadyAsync();
        session.State.Should().BeEquivalentTo(new { Address = second, Error = (string?)null });
        session.State.Revision.Should().BeGreaterThan(unavailable);
        (await AnswersHealthAsync(second)).Should().BeTrue();
        (await AnswersHealthAsync(first)).Should().BeFalse();
        _host.Started.Should().Be(2);
    }

    [Fact]
    public async Task AnAttachedEndpointIsServedAgainOnTheNewPortAfterARealServerIsReplaced()
    {
        IApplicationSession session = StartSession();
        var log = new EndpointLog();
        using IDisposable attached = session.Attach(RecordingEndpoint.Create(ApplicationEndpointTests.Name, ApplicationEndpointTests.Token, [ApplicationEndpointTests.Origin], log));
        Uri first = await NextReadyAsync();
        using ClientWebSocket before = await ApplicationEndpointTests.ConnectAsync(first, ApplicationEndpointTests.Name, ApplicationEndpointTests.Token, ApplicationEndpointTests.Origin);
        (await ApplicationEndpointTests.ExchangeAsync(before, "first")).Should().Be("echo:first");

        // The stopped attempt closes the endpoint's connection; the replacement serves the same endpoint on its new port.
        await StopFirstServerUnderneathAsync(first);
        await ApplicationEndpointTests.Within(log.Cancelled.Task);
        (await ApplicationEndpointTests.EndsAsync(before)).Should().BeTrue();
        _clock.Advance(FirstRetry);
        Uri second = await NextReadyAsync();
        second.Port.Should().NotBe(first.Port);
        using ClientWebSocket after = await ApplicationEndpointTests.ConnectAsync(second, ApplicationEndpointTests.Name, ApplicationEndpointTests.Token, ApplicationEndpointTests.Origin);
        (await ApplicationEndpointTests.ExchangeAsync(after, "second")).Should().Be("echo:second");
        log.Connections.Should().Be(2);
    }

    [Fact]
    public async Task StoppingDuringTheRetryAfterARealServerStopsStartsNothingAndLeavesNoListener()
    {
        IApplicationSession session = StartSession();
        Uri first = await NextReadyAsync();
        await StopFirstServerUnderneathAsync(first);

        session.RequestStop();
        await session.Stopped;
        _clock.Advance(FirstRetry);

        _host.Started.Should().Be(1);
        session.State.Address.Should().BeNull();
        _ready.Reader.TryRead(out _).Should().BeFalse();
        (await AnswersHealthAsync(first)).Should().BeFalse();
    }

    [Fact]
    public async Task StoppingARunningRealServerSessionReleasesItsListener()
    {
        IApplicationSession session = StartSession();
        Uri first = await NextReadyAsync();
        await NextTimerAsync(ProbeInterval);

        session.RequestStop();
        await session.Stopped;

        _host.Servers.Should().ContainSingle().Which.DisposedBySupervisor.Should().BeTrue();
        (await AnswersHealthAsync(first)).Should().BeFalse();
    }

    [Fact]
    public async Task StoppingWhileARealServerStartsLeavesNoServerListening()
    {
        IApplicationSession session = StartSession();
        session.RequestStop();
        await session.Stopped;

        _host.Started.Should().BeLessThanOrEqualTo(1);
        foreach (RealApplicationHost.Attempt attempt in _host.Servers)
        {
            attempt.DisposedBySupervisor.Should().BeTrue();
            (await AnswersHealthAsync(attempt.Address)).Should().BeFalse();
        }
    }

    [Fact]
    public async Task ARealProbeWhoseDeadlineHasPassedReportsNotReadyAndACallerStopThrows()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production).Use<TimeProvider>(new FakeTimeProvider());
        IRunningApplication server = await ServiceLookup.Get<IApplicationHost>().StartAsync(new ApplicationEndpoints(), CancellationToken.None);
        try
        {
            (await server.ProbeAsync(TimeSpan.Zero, CancellationToken.None)).Should().BeFalse();
            using var stopped = new CancellationTokenSource();
            await stopped.CancelAsync();
            Func<Task> probe = () => server.ProbeAsync(TimeSpan.FromSeconds(5), stopped.Token);
            await probe.Should().ThrowAsync<OperationCanceledException>();
            (await server.ProbeAsync(TimeSpan.FromSeconds(5), CancellationToken.None)).Should().BeTrue();
        }
        finally
        {
            await server.DisposeAsync();
        }
    }

    /// <summary>Asks an address's health endpoint directly, so a closed listener shows as not answering.</summary>
    [Fact]
    public async Task ARealHostAskedToFail_IsDownAtItsStop_IsReplacedAtANewRevision_AndIsUpOnlyOnceTheReplacementsPageIsReady()
    {
        IApplicationSession session = StartSession();
        _ = await NextReadyAsync();
        long firstRevision = session.State.Revision;
        long firstReadyAt = _clock.GetTimestamp();
        _pages.Ready(firstRevision, firstReadyAt);
        SpinWait.SpinUntil(() => WebServer() == PartState.Up, TimeSpan.FromSeconds(10)).Should().BeTrue();
        await NextTimerAsync(ProbeInterval);
        long failedAt = _clock.GetTimestamp();

        // The host's lifetime runs its stop callbacks at once: the loss is observed at the request, before the supervisor's
        // next check.
        _host.Servers[0].RequestFailure();
        WebServer().Should().Be(PartState.Down);
        _host.Servers[0].DisposedBySupervisor.Should().BeFalse("the request queues the stop; the supervisor tears the host down");

        _clock.Advance(ProbeInterval);
        await NextTimerAsync(FirstRetry);
        _host.Servers[0].DisposedBySupervisor.Should().BeTrue();
        _clock.Advance(FirstRetry);
        Uri second = await NextReadyAsync();
        long secondRevision = session.State.Revision;
        secondRevision.Should().BeGreaterThan(firstRevision + 1);
        (await AnswersHealthAsync(second)).Should().BeTrue();
        SpinWait.SpinUntil(() => _pages.Asked.Contains(secondRevision), TimeSpan.FromSeconds(10)).Should().BeTrue();
        WebServer().Should().Be(PartState.Down, "the replacement's health alone is not Up");

        long readyAt = _clock.GetTimestamp();
        _pages.Ready(secondRevision, readyAt);
        SpinWait.SpinUntil(() => Lines("status part=webserver.application").Length == 3, TimeSpan.FromSeconds(10)).Should().BeTrue();
        WebServer().Should().Be(PartState.Up);
        session.RequestStop();
        SpinWait.SpinUntil(() => session.Stopped.IsCompleted, TimeSpan.FromSeconds(10)).Should().BeTrue();

        Lines("webserver.application ").Should().Equal(
            $"webserver.application ready attempt=1 revision={firstRevision} timestamp={firstReadyAt}",
            $"webserver.application failed attempt=1 revision={firstRevision} timestamp={failedAt}",
            $"webserver.application ready attempt=2 revision={secondRevision} timestamp={readyAt}");
        Lines("status part=webserver.application").Should().HaveCount(3, "Up, Down at the stop, Up after the replacement; DENICE closing is no failure");
    }

    [Fact]
    public async Task ACrashOfTheRealHost_ReturnsOnceAccepted_AndItsWait_CompletesOnlyOnceTheReplacementsPageIsReady()
    {
        IApplicationSession session = StartSession();
        _ = await NextReadyAsync();
        long firstRevision = session.State.Revision;
        _pages.Ready(firstRevision, _clock.GetTimestamp());
        SpinWait.SpinUntil(() => WebServer() == PartState.Up, TimeSpan.FromSeconds(10)).Should().BeTrue();
        await NextTimerAsync(ProbeInterval);
        long failedAt = _clock.GetTimestamp();
        IApplicationDiagnostics diagnostics = ServiceLookup.Get<IApplicationDiagnostics>();

        RecoveryWatch watch = diagnostics.Crash(CancellationToken.None);
        WebServer().Should().Be(PartState.Down, "the host's stop is observed at the request");
        _host.Servers[0].DisposedBySupervisor.Should().BeFalse("the crash queues the stop; the supervisor tears the host down");
        Task<RecoveryEvidence> wait = diagnostics.WaitAsync(watch, TimeSpan.FromSeconds(30), CancellationToken.None);
        _clock.Advance(ProbeInterval);
        await NextTimersAsync(TimeSpan.FromSeconds(30), FirstRetry);
        _host.Servers[0].DisposedBySupervisor.Should().BeTrue();
        _clock.Advance(FirstRetry);
        Uri second = await NextReadyAsync();
        long secondRevision = session.State.Revision;
        (await AnswersHealthAsync(second)).Should().BeTrue();
        SpinWait.SpinUntil(() => _pages.Asked.Contains(secondRevision), TimeSpan.FromSeconds(10)).Should().BeTrue();
        SpinWait.SpinUntil(() => wait.IsCompleted, TimeSpan.FromMilliseconds(100)).Should().BeFalse("the replacement's health alone is not its recovery");

        long readyAt = _clock.GetTimestamp();
        _pages.Ready(secondRevision, readyAt);
        SpinWait.SpinUntil(() => wait.IsCompleted, TimeSpan.FromSeconds(10)).Should().BeTrue();

        (await wait).Should().Be(new RecoveryEvidence(IStatus.WebServerApplication, failedAt, readyAt, secondRevision));
        watch.Dispose();
        _host.Started.Should().Be(2, "the ordinary supervisor made the replacement; the crash started nothing");
        session.RequestStop();
        SpinWait.SpinUntil(() => session.Stopped.IsCompleted, TimeSpan.FromSeconds(10)).Should().BeTrue();
    }

    private static async Task<bool> AnswersHealthAsync(Uri address)
    {
        try
        {
            using var client = new HttpClient();
            using HttpResponseMessage response = await client.GetAsync(new Uri(address, "/health")).ConfigureAwait(false);
            return response.IsSuccessStatusCode
                && string.Equals(await response.Content.ReadAsStringAsync().ConfigureAwait(false), "ready", StringComparison.Ordinal);
        }
        catch (HttpRequestException)
        {
            return false;
        }
    }

    // The web server's state at the status door, or null before it reported.
    private static PartState? WebServer() =>
        ServiceLookup.Get<IStatus>().Read(IStatus.WebServerApplication) is { State: MachineFactState.Known } fact ? fact.Value : null;

    // Begins the test's layer, which ends once the session has been asked to stop and the servers are released (see
    // DisposeAsync): the real services, with the supervisor's observed clock and the host of real servers.
    private IApplicationSession StartSession()
    {
        // The status door and the web server's Diagnostics are this test's own (_registered); its page readiness is the test's.
        _layer = TestLookup.Begin(Unfaked.Production)
            .Use<TimeProvider>(ObservedClock.Create(_clock, _timers.Writer))
            .Use<IApplicationHost>(_host)
            .Use(TestBrowserDiagnostics.Create(_pages))
            .Use(_console.Console);
        _session = ServiceLookup.Get<ApplicationSessionMaker>()(address => _ready.Writer.TryWrite(address), null);
        _session.Start();
        return _session;
    }

    // The output lines that start so, without their run-clock times.
    private string[] Lines(string start) =>
        [.. _console.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(line => line.StartsWith(start, StringComparison.Ordinal))
            .Select(line => line[..line.LastIndexOf(" ms=", StringComparison.Ordinal)])];

    private Task<Uri> NextReadyAsync() => WhileSupervisingAsync(_ready.Reader.ReadAsync().AsTask());

    /// <summary>Waits for <paramref name="next"/>, failing at once if the supervisor ends first.</summary>
    private async Task<T> WhileSupervisingAsync<T>(Task<T> next)
    {
        Task first = await Task.WhenAny(next, _session!.Stopped).ConfigureAwait(false);
        first.Should().BeSameAs(next, "the supervisor ended early: {0}", _session.Stopped.Exception);
        return await next.ConfigureAwait(false);
    }

    /// <summary>Stops the first real server once the supervisor watches it, and waits until the supervisor is in its first retry delay.</summary>
    private async Task StopFirstServerUnderneathAsync(Uri first)
    {
        await NextTimerAsync(ProbeInterval).ConfigureAwait(false);
        await _host.Servers[0].StopUnderneathAsync().ConfigureAwait(false);
        (await AnswersHealthAsync(first).ConfigureAwait(false)).Should().BeFalse();
        _clock.Advance(ProbeInterval);
        await NextTimerAsync(FirstRetry).ConfigureAwait(false);
    }

    /// <summary>
    /// Reads timer requests until each expected one has come, in any order (the supervisor's and a wait's deadline run on
    /// their own threads); only the ten-second start and teardown limits may come besides.
    /// </summary>
    private async Task NextTimersAsync(params TimeSpan[] expected)
    {
        var left = expected.ToList();
        while (left.Count > 0)
        {
            TimeSpan due = await WhileSupervisingAsync(_timers.Reader.ReadAsync().AsTask()).ConfigureAwait(false);
            if (!left.Remove(due))
            {
                due.Should().Be(TenSecondLimit, "only the start and teardown limits may come besides {0}", string.Join(", ", left));
            }
        }
    }

    /// <summary>Reads the supervisor's timer requests up to the expected one; only the ten-second start and teardown limits may come first.</summary>
    private async Task NextTimerAsync(TimeSpan expected)
    {
        while (true)
        {
            TimeSpan due = await WhileSupervisingAsync(_timers.Reader.ReadAsync().AsTask()).ConfigureAwait(false);
            if (due == expected)
            {
                return;
            }

            due.Should().Be(TenSecondLimit, "only the start and teardown limits may precede the {0} delay", expected);
        }
    }
}
