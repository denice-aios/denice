// Copyright (c) Denice.ai. All rights reserved.

using System;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.TestHelpers;
using Denice.Updates;
using FluentAssertions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Denice.Runtime.Tests;

/// <summary>
/// How Denice reports production's end (<see cref="ShutdownReport"/>, the report <c>Program.Main</c> hands
/// <c>ServiceLookup.Run</c>): each Dispose that threw on standard error, making an exit of 0 into 1 while any other exit code
/// stands, and in a diagnostics run the disposal's line with how long it took, on the test's clock.
/// </summary>
public sealed class ShutdownReportTests
{
    private readonly FakeTimeProvider clock = new(new DateTimeOffset(2026, 12, 18, 9, 0, 0, TimeSpan.Zero));
    private readonly RecordingConsole console = new();

    [Fact]
    public void ADiagnosticsRun_WritesHowManyServicesWereDisposed_AndHowLongItTook()
    {
        using TestLayer t = Begin(script: "run.yaml");
        var report = new ShutdownReport();

        report.Disposing();
        clock.Advance(TimeSpan.FromMilliseconds(42));
        int exit = report.Disposed(0, new ServiceDisposal(23, [], []));

        exit.Should().Be(0);
        console.Output.Should().Be($"shutdown disposed=23 kept=0 failed=0 duration-ms=42\n");
        console.Error.Should().BeEmpty();
    }

    [Fact]
    public void AnyOtherCommand_AddsNoLineToItsOutput()
    {
        using TestLayer t = Begin(script: null);
        var report = new ShutdownReport();

        report.Disposing();
        int exit = report.Disposed(0, new ServiceDisposal(23, [], []));

        exit.Should().Be(0);
        console.Output.Should().BeEmpty();
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 1)]
    [InlineData(LoaderProtocol.ExitRestartIntoNewerVersion, LoaderProtocol.ExitRestartIntoNewerVersion)]
    public void ADisposeThatThrew_IsNamedOnStandardError_AndAnExitOfZeroBecomesOne(int exitCode, int expected)
    {
        using TestLayer t = Begin(script: "run.yaml");
        var report = new ShutdownReport();

        report.Disposing();
        int exit = report.Disposed(exitCode, new ServiceDisposal(3, [], [new DisposeFailure(typeof(ShutdownReportTests), new InvalidOperationException("the X11 watch was already closed"))]));

        exit.Should().Be(expected);
        console.Error.Should().Be($"DENICE could not dispose ShutdownReportTests at shutdown: the X11 watch was already closed\n");
        console.Output.Should().Be($"shutdown disposed=3 kept=0 failed=1 duration-ms=0\n");
    }

    [Fact]
    public void AServiceKeptUndisposed_IsNamedWithWhy_AndLeavesTheExitCodeAsItIs()
    {
        using TestLayer t = Begin(script: "run.yaml");
        var report = new ShutdownReport();

        report.Disposing();
        int exit = report.Disposed(1, new ServiceDisposal(5, [new KeptService(typeof(ShutdownReportTests), "Chromium did not close")], []));

        exit.Should().Be(1);
        console.Error.Should().Be("DENICE kept ShutdownReportTests undisposed at shutdown: Chromium did not close\n");
        console.Output.Should().Be("shutdown disposed=5 kept=1 failed=0 duration-ms=0\n");
    }

    private TestLayer Begin(string? script)
    {
        TestLayer t = TestLookup.Begin(Unfaked.Production);
        t.SimulateFileSystem();
        t.Use<TimeProvider>(clock).Use(console.Console);
        t.Settings(s => s.Override(RunSettings.DiagnosticsScript, script));
        return t;
    }
}
