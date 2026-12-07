// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Desktop.Browser;
using Denice.TestHelpers;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The reporter of the web engine's graphics (status engineering design S4) against an OS exit signal with no process
/// behind it (<see cref="FakeProcessExits"/>): an announced process is Up and watched; its end is Down, with the exit code
/// when the OS gives one; the next process's announcement is Up again; the end of a process that is no longer the current
/// one, or of any once the browser has stopped watching, is not reported; a process the OS refuses to watch is noted.
/// </summary>
public sealed class GraphicsProcessReporterTests
{
    private readonly StatusLog _status = new();
    private readonly FakeProcessExits _exits = new();
    private readonly RecordingConsole _console = new();

    [Fact]
    public async Task AnAnnouncedProcess_IsUp_AndItsEnd_IsDownWithTheExitCode()
    {
        using TestLayer t = Begin();
        var reporter = new GraphicsProcessReporter();

        Task watched = reporter.Announced(41);
        Assert.Equal(["webengine.graphics up gpu process 41 started"], _status.Reports);

        _exits.Exit(41, 139);
        await watched;

        Assert.Equal(["webengine.graphics up gpu process 41 started", "webengine.graphics down gpu process 41 exited 139"], _status.Reports);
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
    public async Task TheNextProcessAfterACrash_AnnouncesItself_AndIsUpAgain()
    {
        using TestLayer t = Begin();
        var reporter = new GraphicsProcessReporter();

        Task first = reporter.Announced(41);
        _exits.Exit(41, 139);
        await first;
        Task second = reporter.Announced(42);

        Assert.Equal(
            ["webengine.graphics up gpu process 41 started", "webengine.graphics down gpu process 41 exited 139", "webengine.graphics up gpu process 42 started"],
            _status.Reports);
        _exits.Exit(42, 0);
        await second;
    }

    [Fact]
    public async Task TheEndOfAProcessNoLongerCurrent_IsNotReported()
    {
        using TestLayer t = Begin();
        var reporter = new GraphicsProcessReporter();

        Task first = reporter.Announced(41);
        Task second = reporter.Announced(42);
        _exits.Exit(41, 139);
        await first;

        Assert.Equal(["webengine.graphics up gpu process 41 started", "webengine.graphics up gpu process 42 started"], _status.Reports);
        _exits.Exit(42, 0);
        await second;
        Assert.Equal("webengine.graphics down gpu process 42 exited 0", _status.Reports[^1]);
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

        Assert.Equal(["webengine.graphics up gpu process 41 started"], _status.Reports);
    }

    [Fact]
    public async Task AProcessTheOsRefusesToWatch_IsNoted_AndNeverReportedDown()
    {
        using TestLayer t = Begin();
        var reporter = new GraphicsProcessReporter();

        Task watched = reporter.Announced(41);
        _exits.Refuse(41);
        await watched;

        Assert.Equal(["webengine.graphics up gpu process 41 started"], _status.Reports);
        Assert.Contains("could not watch", _console.Error, StringComparison.Ordinal);
        Assert.Contains("kevent failed with errno 1.", _console.Error, StringComparison.Ordinal);
    }

    private TestLayer Begin() => TestLookup.Begin(Unfaked.Fail)
        .Use(RecordingStatus.Create(_status))
        .Use<IProcessExits>(_exits)
        .Use(_console.Console)
        .Shared(_ => new GraphicsLosses());
}
