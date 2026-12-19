// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Linq;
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

    private interface IHeld
    {
    }

    private interface IListed
    {
    }

    private interface IBroken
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
                r.Shared<IThrowing>(_ => new Throwing(FailToRelease));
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
                r.Shared<Recorded>(_ => new Recorded(lookup, events, report, "older"));
                r.Shared<IOlder>(l => l.Get<Recorded>());
            },
            () => Ran(0),
            report);

        Assert.Equal(["ran", "disposing", "older disposed, seeing still", "reported exit 0: 1 disposed, 0 failed, seeing still"], events);
    }

    [Fact]
    public void AThreadStillRunningAfterProductionEnded_FailsLoudly_NamingWhatItAskedFor()
    {
        var report = new RecordedReport(lookup, events);
        using var ended = new ManualResetEventSlim();
        InvalidOperationException? asked = null;
        InvalidOperationException? listed = null;
        var stillRunning = new Thread(() =>
        {
            ended.Wait();
            asked = Record(() => lookup.Fast<IStill>());
            listed = Record(() => lookup.AllOf<IListed>());
        });

        _ = lookup.Run(
            r =>
            {
                Register(r, report);
                r.Add<IListed>(new Listed());
            },
            () =>
            {
                stillRunning.Start();
                return 0;
            },
            report);
        ended.Set();
        stillRunning.Join();

        Assert.Equal("IStill: asked for after its layer ended (production ends when the app shuts down); an ended layer hands out and builds nothing", Assert.IsType<InvalidOperationException>(asked!).Message);
        Assert.StartsWith("IListed: asked for after its layer ended", Assert.IsType<InvalidOperationException>(listed!).Message, StringComparison.Ordinal);
        Assert.StartsWith("IOlder: asked for after its layer ended", Assert.Throws<InvalidOperationException>(() => lookup.Get<IOlder>()).Message, StringComparison.Ordinal);
        Assert.StartsWith("IStill: asked for after its layer ended", Assert.Throws<InvalidOperationException>(() => lookup.Production<IStill>()).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AStartThatFails_DisposesWhatItAlreadyBuilt_NewestFirst_AndNamesEachDisposeThatThrew()
    {
        var report = new RecordedReport(lookup, events);

        ServiceRegistrationException failure = Assert.Throws<ServiceRegistrationException>(() => lookup.Run(
            r =>
            {
                r.Shared<IThrowing>(_ => new Throwing(FailToRelease));
                r.Shared<IOlder>(_ => new Recorded(lookup, events, report, "older"));
                r.Shared<INewer>(_ => new Recorded(lookup, events, report, "newer"));
                r.Shared<IBroken>(l => throw new InvalidOperationException("the broken service cannot be built"));
            },
            () => Ran(0),
            report));

        // Newest first: the two recorded services, then the one registered first. Production never became current, so a
        // Dispose that asks for another service fails too; each is named.
        Assert.Empty(events);
        Assert.StartsWith("IBroken: its factory threw InvalidOperationException", failure.Problems[0], StringComparison.Ordinal);
        Assert.Equal(
            [
                "Recorded: could not be disposed after the failed start: ServiceLookup.Start has not completed: call it once at the composition point before getting a service.",
                "Recorded: could not be disposed after the failed start: ServiceLookup.Start has not completed: call it once at the composition point before getting a service.",
                "Throwing: could not be disposed after the failed start: the throwing service could not be disposed",
            ],
            failure.Problems.Skip(1));
        Assert.Equal(2, report.Threads.Count);
    }

    [Fact]
    public void AServiceAHoldKeeps_IsLeftUndisposed_AndListedWithWhy_WhileTheRestAreDisposed()
    {
        var report = new RecordedReport(lookup, events);
        using var held = new Held();

        _ = lookup.Run(
            r =>
            {
                Register(r, report);
                r.Shared<IHeld>(_ => held);
                r.Add<IShutdownHold>(new HoldOf(held, lookup));
            },
            () => Ran(0),
            report);

        Assert.Equal(0, held.Disposals);
        KeptService kept = Assert.Single(report.Disposal!.Kept);
        Assert.Equal(typeof(Held), kept.Service);
        Assert.Equal("its native owner may still use it; production still answers still", kept.Reason);
        Assert.Equal(["ran", "disposing", "newer disposed, seeing still", "older disposed, seeing still", "reported exit 0: 2 disposed, 0 failed, seeing still"], events);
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
        test.Shared<IOlder>(_ => new Recorded(lookup, events, report, "older"));
        test.Shared<IThrowing>(_ => new Throwing(FailToRelease));
        test.Shared<INewer>(_ => new Recorded(lookup, events, report, "newer"));
        _ = lookup.Fast<IOlder>();
        _ = lookup.Fast<IThrowing>();
        _ = lookup.Fast<INewer>();

        AggregateException failure = Assert.Throws<AggregateException>(() => lookup.End(test));

        Assert.Equal("the throwing service could not be disposed", Assert.Single(failure.InnerExceptions).Message);
        Assert.StartsWith("1 of the 3 services the test layer disposed threw: Throwing.", failure.Message, StringComparison.Ordinal);
        Assert.Equal(["newer disposed, seeing still", "older disposed, seeing still"], events);
        Assert.Throws<InvalidOperationException>(() => test.Shared<IStill>(_ => new Still()));
    }

    private static InvalidOperationException? Record(Action ask)
    {
        try
        {
            ask();
            return null;
        }
        catch (InvalidOperationException error)
        {
            return error;
        }
    }

    private static void FailToRelease() => throw new InvalidOperationException("the throwing service could not be disposed");

    private int Ran(int exitCode)
    {
        events.Add("ran");
        return exitCode;
    }

    private void Register(Registrar r, RecordedReport report)
    {
        r.Shared<IStill>(_ => new Still());
        r.Shared<IOlder>(_ => new Recorded(lookup, events, report, "older"));
        r.Shared<INewer>(_ => new Recorded(lookup, events, report, "newer"));
    }

    /// <summary>The service every Dispose and the report ask for, to show production still answers.</summary>
    private sealed class Still : IStill
    {
        public string Name => "still";
    }

    /// <summary>Records its disposal, the thread it ran on and what production still answers then.</summary>
    private sealed class Recorded(Lookup lookup, List<string> events, RecordedReport report, string name) : IOlder, INewer, IDisposable
    {
        public void Dispose()
        {
            report.Threads.Add(Thread.CurrentThread);
            events.Add($"{name} disposed, seeing {lookup.Fast<IStill>().Name}");
        }
    }

    /// <summary>An item a still-running thread lists after production ended.</summary>
    private sealed class Listed : IListed
    {
    }

    /// <summary>A service something outside .NET may still use: it counts how often it was disposed.</summary>
    private sealed class Held : IHeld, IDisposable
    {
        public int Disposals { get; private set; }

        public void Dispose() => Disposals++;
    }

    /// <summary>Keeps one service, asking production while it ends, as the desktop's hold asks its run.</summary>
    private sealed class HoldOf(object kept, Lookup lookup) : IShutdownHold
    {
        public string? Keeps(object service) =>
            ReferenceEquals(service, kept) ? $"its native owner may still use it; production still answers {lookup.Fast<IStill>().Name}" : null;
    }

    /// <summary>A service whose Dispose fails: it runs the release it was given, which throws.</summary>
    private sealed class Throwing(Action release) : IThrowing, IDisposable
    {
        public void Dispose() => release();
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
