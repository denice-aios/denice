// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.TestHelpers;
using FluentAssertions;
using Xunit;

namespace Denice.Runtime.Tests;

/// <summary>
/// The <c>run.diagnosticsScript</c> setting (<c>gui --run.diagnosticsScript &lt;path&gt;</c>), given here by the test's
/// settings as a test gives every setting: the script is read once and passes the four gates before any
/// window, a failure names the file and the line and ends the launch with exit code 1 without opening the desktop, a
/// relative path is read from the current directory, the settings its <c>settings</c> gives are the run's before the
/// desktop opens and are never saved, one read before the script was loaded is refused at its line, and the run starts
/// only when the boot show finishes.
/// </summary>
public sealed class DiagnosticsCliTests
{
    private const string YourScript = "language: denice-script/1\nrun:\n  - call:\n      action: diagnostics.show\n      with: { card: os }\n"
        + "  - call:\n      action: diagnostics.show\n      with: { card: cpu }\n  - end:\n";

    private const string UnreadableFacts = "the machine facts could not be read";

    [Fact]
    public async Task AScriptThatFailsAGate_NamesTheFileAndLine_AndNeverOpensTheDesktop()
    {
        bool opened = false;
        using Launch launch = Prepare((_, _) => opened = true);
        string path = launch.Write("broken.yaml", "language: denice-script/1\nrun:\n  - call:\n      action: diagnostics.show\n      with: { card: os }\n");

        int exit = await launch.RunAsync(record: "out.mp4", script: path);

        exit.Should().Be(1);
        launch.Console.Error.Should().Contain($"DENICE diagnostics script {path}: Line ");
        opened.Should().BeFalse("a script that fails a gate ends the launch before any window");
        launch.Console.Output.Should().NotContain("startup event=", "the start's timeline begins only once the script is loaded");
    }

    [Fact]
    public async Task AMissingScript_IsNamedOnStandardError_AndNeverOpensTheDesktop()
    {
        bool opened = false;
        using Launch launch = Prepare((_, _) => opened = true);
        string path = Path.Combine(launch.Home, "missing.yaml");

        int exit = await launch.RunAsync(script: path);

        exit.Should().Be(1);
        launch.Console.Error.Should().Contain($"DENICE diagnostics script {path}: ");
        opened.Should().BeFalse();
    }

    [Fact]
    public async Task ARelativePath_IsReadFromTheCurrentDirectory_AndTheRunWaitsForTheBootShow()
    {
        using Launch launch = Prepare(null);
        _ = launch.Write("show.yaml", YourScript);

        int exit = await launch.RunAsync(record: "out.mp4", script: "show.yaml");

        exit.Should().Be(1, "the boot show never reached its thump, so the run never started");
        launch.Console.Error.Should().NotContain("DENICE diagnostics script", "the relative path was read and loaded");
        launch.Console.Error.Should().Contain("DENICE diagnostics run did not start: the boot show did not reach its thump.");
    }

    [Fact]
    public async Task ARunStartedByTheBootShow_IsStoppedWhenTheDesktopCloses_AndTheExitIsNonzero()
    {
        using Launch launch = Prepare((startup, _) => startup.Thump());
        string path = launch.Write("show.yaml", YourScript);

        int exit = await launch.RunAsync(script: path);

        exit.Should().Be(1, "no screen showed the first card, which opens Diagnostics, before the desktop closed");
        launch.Console.Output.Should().Contain("startup event=thump ms=");
        launch.Console.Output.Should().Contain("diagnostics run state=Stopped");
    }

    [Fact]
    public async Task ARecordedRunWhoseFactsCannotBeRead_StopsTheRecording_AndReportsTheRunFailed()
    {
        bool endRequested = false;
        Launch? running = null;
        string? errorWhenEndRequested = null;
        using Launch launch = Prepare(
            (startup, control) =>
            {
                startup.Thump();
                endRequested = SpinWait.SpinUntil(() => control.EndRequested, TimeSpan.FromSeconds(10));
                errorWhenEndRequested = running!.Console.Error;
            },
            unreadableFacts: true);
        running = launch;
        string path = launch.Write("show.yaml", YourScript);

        int exit = await launch.RunAsync(record: "out.mp4", script: path);

        exit.Should().Be(1, "the run failed");
        endRequested.Should().BeTrue("a run that fails still stops its recording, which ends the recorded desktop run");
        launch.Console.Error.Should().Contain($"DENICE diagnostics run failed: {UnreadableFacts}");
        errorWhenEndRequested.Should().Contain($"DENICE diagnostics run failed: {UnreadableFacts}", "why the run ended is written before its stop closes the desktop, so a crash in the browser's shutdown cannot lose it");
        launch.Console.Error.Should().NotContain("DENICE could not start", "the desktop started; the diagnostics run failed");
        launch.Console.Output.Should().NotContain("startup event=failed");
    }

    [Fact]
    public async Task TheRunsResult_IsWrittenBeforeTheDesktopShutsDown()
    {
        string? errorAtShutdown = null;
        using Launch launch = Prepare(null, atShutdown: console => errorAtShutdown = console.Error);
        string path = launch.Write("show.yaml", YourScript);

        int exit = await launch.RunAsync(record: "out.mp4", script: path);

        exit.Should().Be(1, "the boot show never reached its thump, so the run never started");
        errorAtShutdown.Should().Contain("DENICE diagnostics run did not start: the boot show did not reach its thump.", "the browser engine's shutdown can end the process, so the run's result is out before it");
    }

    [Fact]
    public async Task AScriptsSettings_AreTheRunsFromBeforeTheDesktopOpens_AndNeverSaved()
    {
        string? zoomAtOpen = null;
        string? providerAtOpen = null;
        using Launch launch = Prepare((_, _) =>
        {
            SettingValue zoom = ServiceLookup.Get<ISettings>().Describe(ServiceLookup.Get<ISettingsCatalog>().Find("orb.zoom")!);
            zoomAtOpen = zoom.Text;
            providerAtOpen = zoom.From.ToString();
        });
        string path = launch.Write("zoom.yaml", "language: denice-script/1\nsettings:\n  orb.zoom: 200%\nrun:\n  - end:\n");

        _ = await launch.RunAsync(script: path);

        zoomAtOpen.Should().Be("200%", "the first frame reads the script's orb.zoom");
        providerAtOpen.Should().Be("diagnostics-script");
        ServiceLookup.Get<IFileReader>().Exists(Path.Combine(ServiceLookup.Get<IUserDataFolder>().Path, "settings.yaml")).Should().BeFalse("a script's settings are never saved");
    }

    [Fact]
    public async Task AScriptSettingASettingReadBeforeItWasLoaded_NamesTheFileAndLine_AndNeverOpensTheDesktop()
    {
        bool opened = false;
        using Launch launch = Prepare((_, _) => opened = true);
        string path = launch.Write("late.yaml", "language: denice-script/1\nsettings:\n  orb.zoom: 200%\n  run.diagnosticsScript: other.yaml\nrun:\n  - end:\n");

        int exit = await launch.RunAsync(script: path);

        exit.Should().Be(1);
        launch.Console.Error.Should().Contain($"DENICE diagnostics script {path}: Line 4: run.diagnosticsScript was read before this script was loaded.");
        opened.Should().BeFalse();
    }

    [Fact]
    public async Task WithoutAScript_TheDesktopRunsAsBefore()
    {
        using Launch launch = Prepare((startup, _) => startup.Thump());

        int exit = await launch.RunAsync(duration: TimeSpan.FromSeconds(1));

        exit.Should().Be(0, launch.Console.Error);
        launch.Console.Output.Should().NotContain("diagnostics run");
    }

    private static Launch Prepare(Action<IStartupTimeline, IRunControl>? during, bool unreadableFacts = false, Action<RecordingConsole>? atShutdown = null)
    {
        var console = new RecordingConsole();
        TestLayer t = TestLookup.Begin(Unfaked.Production);
        t.SimulateFileSystem();
        string home = ServiceLookup.Get<IDirectoryWriter>().CreateTempSubdirectory("denice-diagnostics-cli-");
        t.Use(FakeEnvironment.Create(
            home: home,
            currentDirectory: home,
            variables: new Dictionary<string, string>(StringComparer.Ordinal) { ["LOCALAPPDATA"] = home }));
        t.Use(console.Console);
        t.Use(FakeDesktop.Create(0, null, during: during, atShutdown: () => atShutdown?.Invoke(console)));
        if (unreadableFacts)
        {
            t.Use(UnreadableMachineFacts.Create(UnreadableFacts));
        }

        return new Launch(t, console, home);
    }

    /// <summary>One launch's test layer, console and home folder (also its current directory); disposing it ends the layer.</summary>
    private sealed record Launch(TestLayer Layer, RecordingConsole Console, string Home) : IDisposable
    {
        public void Dispose() => Layer.Dispose();

        internal string Write(string name, string text)
        {
            string path = Path.Combine(Home, name);
            ServiceLookup.Get<IFileWriter>().WriteAllText(path, text);
            return path;
        }

        // Opens the desktop with the run settings the test gives, as the command line would.
        internal Task<int> RunAsync(string? record = null, string? script = null, TimeSpan? duration = null)
        {
            Layer.Settings(s => s.Override(RunSettings.Record, record)
                .Override(RunSettings.DiagnosticsScript, script)
                .Override(RunSettings.Duration, duration));
            return new Program(["gui"]).Run();
        }
    }
}
