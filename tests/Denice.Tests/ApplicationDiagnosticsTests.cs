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
/// timestamp. The status door is a fresh real one; the page's readiness is the test's.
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
