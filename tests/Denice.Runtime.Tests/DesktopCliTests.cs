// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.TestHelpers;
using Denice.Updates;
using FluentAssertions;
using Xunit;

namespace Denice.Runtime.Tests;

/// <summary>
/// Checks that desktop recording failures reach the invoking CI process, that the run's results are written before the
/// desktop shuts down, its browser engine last, and that a run setting the command line gives a refused value stops the
/// launch before the desktop opens.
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

    [Theory]
    [InlineData("2.5")]
    [InlineData("soon")]
    public async Task TheRetiredRunDuration_IsRefusedOnTheCommandLine_AndStopsTheLaunch(string seconds)
    {
        var console = new RecordingConsole();
        bool opened = false;
        IPlatformDesktop desktop = FakeDesktop.Create(0, null, during: (_, _) => opened = true);
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        t.Use(console.Console);
        FakeDesktop.Install(t, desktop);

        int exit = await new Program(["gui", "--run.duration", seconds]).Run();

        exit.Should().Be(1, "run.duration is retired: the command line no longer has the option, so it does not parse");
        opened.Should().BeFalse("a refused option stops the launch before the desktop opens");
        console.Output.Should().NotContain("startup event=");
    }

    [Fact]
    public async Task ARunSettingOnTheCommandLine_ReachesTheRunThroughISettings()
    {
        var console = new RecordingConsole();
        string? read = null;
        IPlatformDesktop desktop = FakeDesktop.Create(0, null, during: (_, _) => read = ServiceLookup.Get<ISettings>().Read(RunSettings.RecordingOutputPath));
        using TestLayer t = BeginWithOwnCommandLine(console, desktop);

        int exit = await new Program(["gui", "--recording.outputPath", "capture.mp4"]).Run();

        exit.Should().Be(0, console.Error);
        read.Should().Be("capture.mp4");
        ServiceLookup.Get<ISettingsManager>().Describe(RunSettings.RecordingOutputPath).From.Should().Be(new SettingsProviderId("command-line"));
    }

    [Fact]
    public async Task TheDesktopsCommandLineSettings_ReachTheRunThroughISettings()
    {
        var console = new RecordingConsole();
        string? debugPort = null;
        string? size = null;
        bool? updates = null;
        IPlatformDesktop desktop = FakeDesktop.Create(0, null, during: (_, _) =>
        {
            debugPort = Shown("browser.debugPort");
            size = Shown("recording.size");
            updates = ServiceLookup.Get<ISettings>().Read(UpdateSettings.Enabled);
        });
        using TestLayer t = BeginWithOwnCommandLine(console, desktop);

        int exit = await new Program(["gui", "--browser.debugPort", "9222", "--recording.size", "1280x720", "--updates.enabled", "false"]).Run();

        exit.Should().Be(0, console.Error);
        debugPort.Should().Be("9222");
        size.Should().Be("1280x720");
        updates.Should().BeFalse();
        ServiceLookup.Get<ISettingsManager>().Describe(Registered("browser.debugPort")).From.Should().Be(new SettingsProviderId("command-line"));
        ServiceLookup.Get<ISettingsManager>().Describe(Registered("recording.size")).From.Should().Be(new SettingsProviderId("command-line"));
    }

    [Fact]
    public async Task SettingsNull_OnTheCommandLine_GivesASettingThatAllowsIt_AnExplicitNull()
    {
        var console = new RecordingConsole();
        using TestLayer t = BeginWithOwnCommandLine(console, FakeDesktop.Create(0, null));
        t.Settings(s => s.PassThrough(RunSettings.RecordingOutputPath));

        int exit = await new Program(["gui", "--settings-null", "recording.size"]).Run();

        exit.Should().Be(0, console.Error);
        ServiceLookup.Get<ISettingsManager>().Describe(Registered("recording.size")).Should().Be(
            new SettingValue(Registered("recording.size"), null, new SettingsProviderId("command-line"), new SettingsProviderId("test"), null));
    }

    [Theory]
    [InlineData("browser.debugPort", "--settings-null browser.debugPort: browser.debugPort cannot be null.")]
    [InlineData("updates.channel", "--settings-null updates.channel: updates.channel cannot be null.")]
    public async Task SettingsNull_OfASettingThatHasNoNull_StopsTheLaunch(string name, string refusal)
    {
        var console = new RecordingConsole();
        bool opened = false;
        using TestLayer t = BeginWithOwnCommandLine(console, FakeDesktop.Create(0, null, during: (_, _) => opened = true));

        int exit = await new Program(["gui", "--settings-null", name]).Run();

        exit.Should().Be(1);
        console.Error.Should().Contain(refusal);
        opened.Should().BeFalse();
    }

    [Fact]
    public async Task TheRetiredRunRecordOption_DoesNotParse()
    {
        var console = new RecordingConsole();
        using TestLayer t = BeginWithOwnCommandLine(console, FakeDesktop.Create(0, null));

        (await new Program(["gui", "--run.record", "capture.mp4"]).Run()).Should().Be(1);
        (await new Program(["gui", "--webengine.gpuProcess", "in-process"]).Run()).Should().Be(1);
    }

    [Theory]
    [InlineData("--browser.debugPort", "80", "0 to disable, or a port from 1024 to 65535")]
    [InlineData("--recording.size", "1281x720", "window, or <width>x<height> in even pixels from 320x240 to 3840x2160")]
    [InlineData("--updates.channel", "nightly", "pre-release, internal or stable")]
    public async Task ARefusedDesktopSettingOnTheCommandLine_StopsTheLaunch_NamingTheSettingAndWhy(string option, string text, string allowed)
    {
        var console = new RecordingConsole();
        bool opened = false;
        using TestLayer t = BeginWithOwnCommandLine(console, FakeDesktop.Create(0, null, during: (_, _) => opened = true));

        int exit = await new Program(["gui", option, text]).Run();

        exit.Should().Be(1);
        console.Error.Should().Contain($"{option}: '{text}' is not a valid value for {option[2..]}; use {allowed}");
        opened.Should().BeFalse("a refused setting stops the launch before the desktop opens");
    }

    [Fact]
    public async Task ACommandLineATestGaveItsOwnRun_IsNotSeenByALaterTest()
    {
        var console = new RecordingConsole();
        using (TestLayer first = BeginWithOwnCommandLine(console, FakeDesktop.Create(0, null)))
        {
            (await new Program(["gui", "--recording.outputPath", "capture.mp4"]).Run()).Should().Be(0, console.Error);
            ServiceLookup.Get<ISettings>().Read(RunSettings.RecordingOutputPath).Should().Be("capture.mp4");
        }

        using TestLayer later = TestLookup.Begin(Unfaked.Production);

        ServiceLookup.Get<ISettings>().Read(RunSettings.RecordingOutputPath).Should().BeNull("the earlier test's command line was its own");
    }

    private static Setting Registered(string name) =>
        ServiceLookup.Get<ISettings>().Find(name) ?? throw new InvalidOperationException($"{name} is not declared.");

    // A declared setting's value as text, as the command line gives it.
    private static string? Shown(string name)
    {
        Setting setting = Registered(name);
        return setting.Format(ServiceLookup.Get<ISettingsManager>().Describe(setting).Value);
    }

    // A layer over production with its own settings manager (so its own command line), an in-memory home, and the fake desktop.
    private static TestLayer BeginWithOwnCommandLine(RecordingConsole console, IPlatformDesktop desktop)
    {
        TestLayer t = TestLookup.Begin(Unfaked.Production);
        t.SimulateFileSystem();
        string home = ServiceLookup.Get<IDirectoryWriter>().CreateTempSubdirectory("denice-desktop-cli-");
        t.Use(FakeEnvironment.Create(
            home: home,
            variables: new Dictionary<string, string>(StringComparer.Ordinal) { ["LOCALAPPDATA"] = home }));
        t.Use(console.Console);
        FakeDesktop.Install(t, desktop);
        return t;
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
        FakeDesktop.Install(t, desktop);
        t.Settings(s => s.Override(RunSettings.RecordingOutputPath, record ? "capture.mp4" : null));

        return await new Program(["gui"]).Run().ConfigureAwait(false);
    }
}
