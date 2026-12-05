// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.TestHelpers;
using FluentAssertions;
using Xunit;

namespace Denice.Runtime.Tests;

/// <summary>
/// Checks that desktop recording failures reach the invoking CI process, and that the run's results are written before the
/// desktop shuts down, its browser engine last.
/// </summary>
public sealed class DesktopCliTests
{
    private const string AudioFailure = "A browser audio stream's render callback failed.";

    [Theory]
    [InlineData(0, null, null, true, 0)]
    [InlineData(0, "The encoder stopped accepting frames.", null, true, 1)]
    [InlineData(7, "The recorder could not finalize.", null, true, 7)]
    [InlineData(0, null, AudioFailure, true, 1)]
    [InlineData(0, null, AudioFailure, false, 1)]
    [InlineData(0, "The encoder stopped accepting frames.", AudioFailure, true, 1)]
    [InlineData(7, null, AudioFailure, false, 7)]
    public async Task DesktopExit_ReportsRecordingAndAudioFailures(int desktopExit, string? recordingError, string? audioError, bool record, int expectedExit)
    {
        var console = new RecordingConsole();
        IPlatformDesktop desktop = FakeDesktop.Create(desktopExit, recordingError, audioError);

        int exit = await RunAsync(console, desktop, record);

        exit.Should().Be(expectedExit, console.Error);
        console.Output.Should().Contain(desktop.LastFrameStatistics);
        console.Output.Should().Contain("startup event=main ms=0").And.Contain("startup event=ready ms=");
        if (recordingError is not null)
        {
            console.Error.Should().Contain($"DENICE recording failed: {recordingError}");
        }

        if (audioError is not null)
        {
            console.Error.Should().Contain($"DENICE audio failed: {audioError}");
            console.Error.IndexOf("DENICE audio failed", StringComparison.Ordinal).Should().Be(console.Error.LastIndexOf("DENICE audio failed", StringComparison.Ordinal), "the run's audio failure is reported once");
        }
        else
        {
            console.Error.Should().NotContain("DENICE audio failed");
        }
    }

    [Fact]
    public async Task TheStatisticsAndFailuresAreWrittenBeforeTheDesktopShutsDown()
    {
        var console = new RecordingConsole();
        string? outputAtShutdown = null;
        string? errorAtShutdown = null;
        IPlatformDesktop desktop = FakeDesktop.Create(0, "The encoder stopped accepting frames.", AudioFailure, atShutdown: () =>
        {
            outputAtShutdown = console.Output;
            errorAtShutdown = console.Error;
        });

        int exit = await RunAsync(console, desktop, record: true);

        exit.Should().Be(1, console.Error);
        outputAtShutdown.Should().Contain(desktop.LastFrameStatistics, "the browser engine's shutdown can end the process, so the run's results are out before it");
        errorAtShutdown.Should().Contain("DENICE recording failed: The encoder stopped accepting frames.").And.Contain($"DENICE audio failed: {AudioFailure}");
    }

    [Fact]
    public async Task AnAudioFailureTheShutdownFindsIsReportedAndMakesTheExitNonzero()
    {
        const string StreamsOpen = "1 redirected browser audio streams were still open after CEF shutdown.";
        var console = new RecordingConsole();
        IPlatformDesktop desktop = FakeDesktop.Create(0, null, shutdownAudioError: StreamsOpen);

        int exit = await RunAsync(console, desktop, record: true);

        exit.Should().Be(1, "an audio failure found after the results are written still fails the run");
        console.Error.Should().Contain($"DENICE audio failed: {StreamsOpen}");
    }

    private static async Task<int> RunAsync(RecordingConsole console, IPlatformDesktop desktop, bool record)
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        t.SimulateFileSystem();
        string home = ServiceLookup.Get<IDirectoryWriter>().CreateTempSubdirectory("denice-desktop-cli-");
        t.Use(FakeEnvironment.Create(
            home: home,
            variables: new Dictionary<string, string>(StringComparer.Ordinal) { ["LOCALAPPDATA"] = home }));
        t.Use(console.Console);
        t.Use(desktop);

        string[] arguments = record ? ["gui", "--duration", "1", "--record", "capture.mp4"] : ["gui", "--duration", "1"];
        return await new Program(arguments).Run().ConfigureAwait(false);
    }
}
