// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Threading;
using Denice.Composition;
using Denice.Updates;
using Xunit;

namespace Denice.Tests.Composition;

/// <summary>
/// Production's end (<see cref="ServiceLookup.Run"/>, the path <c>Program.Main</c> takes): however the app ends, every
/// service production built and kept is disposed once, newest first, on the thread that ran the app, while production is
/// still current, and the report hears before and after; a Dispose that throws does not stop the others and is reported.
/// Each test runs its own lookup, with service types no other test asks for, so the fast Get's answers stay its own.
/// </summary>
public sealed class ProductionEndTests
{
    private readonly Lookup lookup = new();
    private readonly List<string> events = [];

    private interface IStill
    {
        string Name { get; }
    }

    private interface IOlder
    {
    }

    private interface INewer
    {
    }

    private interface IThrowing
    {
    }

    /// <summary>
    /// The ways the app returns: the user quits or closes the window (0), a run that failed (1), and a newer version
    /// installed while it ran, which restarts into it (the loader's restart code).
    /// </summary>
    /// <param name="exitCode">The exit code the app returns.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(LoaderProtocol.ExitRestartIntoNewerVersion)]
    public void AnAppThatReturns_HasEveryServiceDisposed_NewestFirst_OnItsOwnThread_WhileProductionStillAnswers(int exitCode)
    {
        Thread main = Thread.CurrentThread;
        var report = new RecordedReport(lookup, events);

        int exited = lookup.Run(r => Register(r, report), () => Ran(exitCode), report);

        Assert.Equal(exitCode, exited);
        Assert.Equal(["ran", "disposing", "newer disposed, seeing still", "older disposed, seeing still", $"reported exit {exitCode}: 2 disposed, 0 failed, seeing still"], events);
        Assert.All(report.Threads, thread => Assert.Same(main, thread));
    }

    [Fact]
    public void AnAppThatThrows_StillHasEveryServiceDisposed_ThenItsExceptionEndsTheProcess()
    {
        var report = new RecordedReport(lookup, events);

        InvalidOperationException fatal = Assert.Throws<InvalidOperationException>(
            () => lookup.Run(r => Register(r, report), () => throw new InvalidOperationException("fatal"), report));

        Assert.Equal("fatal", fatal.Message);
        Assert.Equal(["disposing", "newer disposed, seeing still", "older disposed, seeing still", "reported exit 1: 2 disposed, 0 failed, seeing still"], events);
    }

    [Fact]
    public void ADisposeThatThrows_DoesNotStopTheOthers_AndIsReported_AndTheReportGivesTheExitCode()
    {
        var report = new RecordedReport(lookup, events) { ExitCode = 7 };

        int exited = lookup.Run(
            r =>
            {
                Register(r, report);
                r.Shared<IThrowing>(_ => new Throwing());
            },
            () => Ran(0),
            report);

        Assert.Equal(7, exited);
        Assert.Equal(["ran", "disposing", "newer disposed, seeing still", "older disposed, seeing still", "reported exit 0: 3 disposed, 1 failed, seeing still"], events);
        DisposeFailure failure = Assert.Single(report.Disposal!.Failures);
        Assert.Equal(typeof(Throwing), failure.Service);
        Assert.Equal("the throwing service could not be disposed", failure.Error.Message);
    }

    [Fact]
    public void AServiceHandedOutUnderSeveralTypes_IsDisposedOnce()
    {
        var report = new RecordedReport(lookup, events);

        _ = lookup.Run(
            r =>
            {
                r.Shared<IStill>(_ => new Still());
                r.Shared<Older>(_ => new Older(lookup, events, report));
                r.Shared<IOlder>(l => l.Get<Older>());
            },
            () => Ran(0),
            report);

        Assert.Equal(["ran", "disposing", "older disposed, seeing still", "reported exit 0: 1 disposed, 0 failed, seeing still"], events);
    }

    [Fact]
    public void TheAppRunsOnce()
    {
        _ = lookup.Run(r => r.Shared<IStill>(_ => new Still()), () => 0, new RecordedReport(lookup, events));

        Assert.Throws<InvalidOperationException>(() => lookup.Run(r => { }, () => 0, new RecordedReport(lookup, events)));
        Assert.Throws<ArgumentNullException>(() => new Lookup().Run(r => { }, null!, new RecordedReport(lookup, events)));
        Assert.Throws<ArgumentNullException>(() => new Lookup().Run(r => { }, () => 0, null!));
    }

    [Fact]
    public void EndingATestLayer_WhoseServiceThrowsOnDispose_DisposesTheRest_EndsTheLayer_AndThrowsTheError()
    {
        var report = new RecordedReport(lookup, events);
        lookup.StartForTests(r => r.Shared<IStill>(_ => new Still()));
        Layer test = lookup.Begin(fallsThrough: true);
        test.Shared<IOlder>(_ => new Older(lookup, events, report));
        test.Shared<IThrowing>(_ => new Throwing());
        test.Shared<INewer>(_ => new Newer(lookup, events, report));
        _ = lookup.Fast<IOlder>();
        _ = lookup.Fast<IThrowing>();
        _ = lookup.Fast<INewer>();

        AggregateException failure = Assert.Throws<AggregateException>(() => lookup.End(test));

        Assert.Equal("the throwing service could not be disposed", Assert.Single(failure.InnerExceptions).Message);
        Assert.StartsWith("1 of the 3 services the test layer disposed threw: Throwing.", failure.Message, StringComparison.Ordinal);
        Assert.Equal(["newer disposed, seeing still", "older disposed, seeing still"], events);
        Assert.Throws<InvalidOperationException>(() => test.Shared<IStill>(_ => new Still()));
    }

    private int Ran(int exitCode)
    {
        events.Add("ran");
        return exitCode;
    }

    private void Register(Registrar r, RecordedReport report)
    {
        r.Shared<IStill>(_ => new Still());
        r.Shared<IOlder>(_ => new Older(lookup, events, report));
        r.Shared<INewer>(_ => new Newer(lookup, events, report));
    }

    /// <summary>The service every Dispose and the report ask for, to show production still answers.</summary>
    private sealed class Still : IStill
    {
        public string Name => "still";
    }

    /// <summary>Records its disposal, the thread it ran on and what production still answers then.</summary>
    private abstract class Recorded(Lookup lookup, List<string> events, RecordedReport report, string name) : IDisposable
    {
        public void Dispose()
        {
            report.Threads.Add(Thread.CurrentThread);
            events.Add($"{name} disposed, seeing {lookup.Fast<IStill>().Name}");
        }
    }

    private sealed class Older(Lookup lookup, List<string> events, RecordedReport report) : Recorded(lookup, events, report, "older"), IOlder;

    private sealed class Newer(Lookup lookup, List<string> events, RecordedReport report) : Recorded(lookup, events, report, "newer"), INewer;

    private sealed class Throwing : IThrowing, IDisposable
    {
        public void Dispose() => throw new InvalidOperationException("the throwing service could not be disposed");
    }

    /// <summary>The report: records when it hears, what it hears and what production still answers then.</summary>
    private sealed class RecordedReport(Lookup lookup, List<string> events) : IShutdownReport
    {
        public List<Thread> Threads { get; } = [];

        public ServiceDisposal? Disposal { get; private set; }

        public int? ExitCode { get; init; }

        public void Disposing()
        {
            Threads.Add(Thread.CurrentThread);
            events.Add("disposing");
        }

        public int Disposed(int exitCode, ServiceDisposal disposal)
        {
            Threads.Add(Thread.CurrentThread);
            Disposal = disposal;
            events.Add($"reported exit {exitCode}: {disposal.Disposed} disposed, {disposal.Failures.Count} failed, seeing {lookup.Fast<IStill>().Name}");
            return ExitCode ?? exitCode;
        }
    }
}
