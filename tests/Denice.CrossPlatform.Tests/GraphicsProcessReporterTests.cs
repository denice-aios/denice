// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Desktop.Browser;
using Denice.TestHelpers;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The watcher of the web engine's graphics process (status engineering design S4) against an OS exit signal with no
/// process behind it (<see cref="FakeProcessExits"/>): an announced process is the current one and noted, but not Up (Up
/// waits for the page to draw, GraphicsStatusWatchTests); its end is Down, with the exit code when the OS gives one, and a
/// loss; a new process announced while another is current ends that one as a loss; the end of a process that is no
/// longer the current one, or of any once the browser has stopped watching, is not reported; a process the OS refuses to watch is noted.
/// </summary>
public sealed class GraphicsProcessReporterTests
{
    private readonly StatusLog _status = new();
    private readonly FakeProcessExits _exits = new();
    private readonly RecordingConsole _console = new();

    [Fact]
    public async Task AnAnnouncedProcess_IsCurrentAndNoted_ButNotUp_AndItsEnd_IsDownWithTheExitCode()
    {
        using TestLayer t = Begin();
        var reporter = new GraphicsProcessReporter();

        Task watched = reporter.Announced(41);
        Assert.Equal(41, reporter.Current);
        Assert.Empty(_status.Reports);
        Assert.Matches("^webengine.graphics process=41 started ms=[0-9]+\\n$", _console.Output);

        _exits.Exit(41, 139);
        await watched;

        Assert.Equal(["webengine.graphics down gpu process 41 exited 139"], _status.Reports);
        Assert.Equal(0, reporter.Current);
        Assert.Equal(1, reporter.Losses);
        Assert.True(ServiceLookup.Get<GraphicsLosses>().Take());
    }

    [Fact]
    public async Task AnEndWithNoExitCode_IsDownWithoutOne()
    {
        using TestLayer t = Begin();
        var reporter = new GraphicsProcessReporter();

        Task watched = reporter.Announced(41);
        _exits.Exit(41, null);
        await watched;

        Assert.Equal("webengine.graphics down gpu process 41 exited", _status.Reports[^1]);
    }

    [Fact]
    public async Task TheNextProcessAfterACrash_IsTheCurrentOne_AndNotUpByStarting()
    {
        using TestLayer t = Begin();
        var reporter = new GraphicsProcessReporter();

        Task first = reporter.Announced(41);
        _exits.Exit(41, 139);
        await first;
        Task second = reporter.Announced(42);

        Assert.Equal(["webengine.graphics down gpu process 41 exited 139"], _status.Reports);
        Assert.Equal(42, reporter.Current);
        _exits.Exit(42, 0);
        await second;
        Assert.Equal(2, reporter.Losses);
    }

    [Fact]
    public async Task ANewProcessAnnouncedBeforeTheOsSignalsTheCurrentOnesEnd_EndsItAsALoss_AndItsLaterEndIsNotReported()
    {
        using TestLayer t = Begin();
        var reporter = new GraphicsProcessReporter();

        Task first = reporter.Announced(41);
        Task second = reporter.Announced(42);

        Assert.Equal(["webengine.graphics down gpu process 41 lost; gpu process 42 started"], _status.Reports);
        Assert.Equal(1, reporter.Losses);
        Assert.True(ServiceLookup.Get<GraphicsLosses>().Take());
        Assert.Equal(42, reporter.Current);
        _exits.Exit(41, 139);
        await first;
        Assert.Single(_status.Reports);
        _exits.Exit(42, 0);
        await second;
        Assert.Equal("webengine.graphics down gpu process 42 exited 0", _status.Reports[^1]);
        Assert.Equal(2, reporter.Losses);
    }

    [Fact]
    public async Task OnceStopped_TheCurrentProcessesEnd_IsNotReported()
    {
        using TestLayer t = Begin();
        var reporter = new GraphicsProcessReporter();

        Task watched = reporter.Announced(41);
        reporter.Stop();
        _exits.Exit(41, 0);
        await watched;

        Assert.Empty(_status.Reports);
        Assert.Equal(0, reporter.Losses);
    }

    [Fact]
    public async Task AProcessTheOsRefusesToWatch_IsNoted_AndNeverReportedDown()
    {
        using TestLayer t = Begin();
        var reporter = new GraphicsProcessReporter();

        Task watched = reporter.Announced(41);
        _exits.Refuse(41);
        await watched;

        Assert.Empty(_status.Reports);
        Assert.Contains("could not watch", _console.Error, StringComparison.Ordinal);
        Assert.Contains("kevent failed with errno 1.", _console.Error, StringComparison.Ordinal);
    }

    // The clock notes when each end was observed, for the graphics wait (GraphicsDiagnosticsTests).
    private TestLayer Begin()
    {
        var clock = new FakeTimeProvider();
        return TestLookup.Begin(Unfaked.Fail)
            .Use(RecordingStatus.Create(_status))
            .Use<IProcessExits>(_exits)
            .Use(_console.Console)
            .Use<TimeProvider>(clock)
            .Use(TestRunClock.Create(clock))
            .Shared(_ => new GraphicsLosses());
    }
}
