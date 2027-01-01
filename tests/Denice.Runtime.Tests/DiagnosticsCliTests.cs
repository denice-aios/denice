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
/// desktop opens and are never saved, and the run starts only at the boot show's thump. A script that asks Denice to close
/// (<c>application.stop</c>), or fails, asks for the normal shutdown whether or not it is recorded, and a run that failed
/// makes the exit nonzero.
/// </summary>
public sealed class DiagnosticsCliTests
{
    private const string YourScript = "language: denice-script/1\nrun:\n  - call:\n      action: diagnostics.show\n      with: { card: os }\n"
        + "  - call:\n      action: diagnostics.show\n      with: { card: cpu }\n  - end:\n";

    private const string UnreadableFacts = "the machine facts could not be read";

    private const string StopScript = "language: denice-script/1\nrun:\n  - call:\n      action: application.stop\n  - end:\n";

    private const string FailingScript = "language: denice-script/1\nrun:\n  - call:\n      action: diagnostics.wait\n      with: { since: never-marked, seconds: 1 }\n"
        + "  - call:\n      action: application.stop\n  - end:\n";

    private static readonly string[] ScriptSettingNames = ["recording.size", "browser.debugPort", "updates.channel", "updates.enabled"];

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
        using Launch launch = Prepare((startup, _) => startup.GoOnline());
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
                startup.GoOnline();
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
    public async Task ARunWhoseFactsCannotBeRead_AsksForTheShutdown_AlsoWhenNotRecorded()
    {
        bool endRequested = false;
        using Launch launch = Prepare(
            (startup, control) =>
            {
                startup.GoOnline();
                endRequested = SpinWait.SpinUntil(() => control.EndRequested, TimeSpan.FromSeconds(10));
            },
            unreadableFacts: true);
        string path = launch.Write("show.yaml", YourScript);

        int exit = await launch.RunAsync(script: path);

        exit.Should().Be(1, "the run failed");
        endRequested.Should().BeTrue("a run that fails before its script runs still asks Denice to close, recorded or not");
        launch.Console.Error.Should().Contain($"DENICE diagnostics run failed: {UnreadableFacts}");
    }

    // With a part Down the steps run without waiting for a screen to draw them (Denice is Degraded), so these scripts run
    // to their end on the fake desktop, which has no screen.
    [Theory]
    [InlineData(StopScript, 0, "diagnostics run state=Passed")]
    [InlineData(FailingScript, 1, "diagnostics run state=Failed")]
    public async Task AScriptThatStopsOrFails_AsksForTheShutdown_WithoutARecording_AndTheExitSaysHowItEnded(string script, int expected, string result)
    {
        bool endRequested = false;
        using Launch launch = Prepare((startup, control) =>
        {
            ServiceLookup.Get<IStatus>().Report(IStatus.WebEngineGraphics, PartState.Down, "the test's graphics are down");
            startup.GoOnline();
            endRequested = SpinWait.SpinUntil(() => control.EndRequested, TimeSpan.FromSeconds(10));
        });
        string path = launch.Write("stop.yaml", script);

        int exit = await launch.RunAsync(script: path);

        endRequested.Should().BeTrue("application.stop, or a failure before it, asks Denice to close though nothing is recorded");
        exit.Should().Be(expected, launch.Console.Error);
        launch.Console.Output.Should().Contain(result);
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

    // The desktop never returns to Finish (it threw, or a native fixture failed before its end): disposing the launch, as
    // the gui command's using does, stops the running script and releases the recording's wait for the desktop's end.
    [Fact]
    public async Task DisposingTheLaunch_StopsItsRunningScript_AndReleasesTheRecordingItOpened()
    {
        using Launch launch = Prepare(null);
        launch.Layer.Settings(s => s.Override(RunSettings.RecordingOutputPath, "out.mp4"));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var diagnostics = new DiagnosticsLaunch(Program.NewScreenChannel(ServiceLookup.Get<IConsole>().ErrorWriteLine));
        try
        {
            diagnostics.Show((_, stopping) =>
            {
                using CancellationTokenRegistration watch = stopping.Register(stopped.SetResult);
                entered.SetResult();
                released.Task.Wait(stopping);
                throw new InvalidOperationException("the test released the script: disposing the launch never stopped it");
            });
            diagnostics.Start();
            await entered.Task;

            diagnostics.Dispose();

            stopped.Task.IsCompleted.Should().BeTrue("disposing the launch stops the script it is running");
            ServiceLookup.Get<IRunRecorder>().StopAsync().IsCompleted.Should().BeTrue("disposing the launch releases the recording's wait for the desktop's end, so the run's stop cannot wait forever");
        }
        finally
        {
            released.TrySetResult();
            diagnostics.Dispose();
        }
    }

    [Fact]
    public async Task AScriptsOrbZoom_IsTheRunsFromBeforeTheDesktopOpens_AndNeverSaved()
    {
        string? zoomAtOpen = null;
        string? providerAtOpen = null;
        using Launch launch = Prepare((_, _) =>
        {
            SettingValue zoom = ServiceLookup.Get<ISettingsManager>().Describe(ServiceLookup.Get<ISettings>().Find("orb.zoom")!);
            zoomAtOpen = zoom.Setting.Format(zoom.Value);
            providerAtOpen = zoom.From.ToString();
        });
        string path = launch.Write("zoom.yaml", "language: denice-script/1\nsettings:\n  orb.zoom: 200%\nrun:\n  - end:\n");

        _ = await launch.RunAsync(script: path);

        zoomAtOpen.Should().Be("200%", "the first frame reads the script's orb.zoom");
        providerAtOpen.Should().Be("diagnostics");
        ServiceLookup.Get<IFileReader>().Exists(Path.Combine(ServiceLookup.Get<IUserDataFolder>().Path, "settings.yaml")).Should().BeFalse("a script's settings are never saved");
    }

    [Fact]
    public async Task WithoutAScript_TheDesktopRunsAsBefore()
    {
        using Launch launch = Prepare((startup, _) => startup.GoOnline());

        int exit = await launch.RunAsync();

        exit.Should().Be(0, launch.Console.Error);
        launch.Console.Output.Should().NotContain("diagnostics run");
    }

    [Fact]
    public async Task AScriptsSettings_ReachTheRunThroughISettings_BelowTheCommandLine_AndForNoneAndServerSettings()
    {
        var seen = new Dictionary<string, object?>(StringComparer.Ordinal);
        using Launch launch = Prepare((startup, _) =>
        {
            foreach (string name in ScriptSettingNames)
            {
                SettingValue value = ServiceLookup.Get<ISettingsManager>().Describe(ServiceLookup.Get<ISettings>().Find(name)!);
                seen[name] = $"{value.Setting.Format(value.Value) ?? "null"} from {value.From}";
            }

            startup.GoOnline();
        });
        const string Script = "language: denice-script/1\nsettings:\n  recording.size: null\n  browser.debugPort: 9222\n"
            + "  updates.channel: internal\n  updates.enabled: false\nrun:\n  - call:\n      action: application.stop\n  - end:\n";
        string path = launch.Write("with-settings.yaml", Script);
        launch.Layer.Settings(s => s.Override(RunSettings.DiagnosticsScript, path).PassThrough(RunSettings.RecordingOutputPath));

        _ = await new Program(["gui", "--browser.debugPort", "9333"]).Run();

        seen.Should().Equal(new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["recording.size"] = "null from diagnostics",
            ["browser.debugPort"] = "9333 from command-line",
            ["updates.channel"] = "internal from diagnostics",
            ["updates.enabled"] = "false from diagnostics",
        });
    }

    [Theory]
    [InlineData("  browser.debugPort: 80\n", "Line 3: '80' is not a valid value for browser.debugPort; use 0 to disable, or a port from 1024 to 65535.")]
    [InlineData("  browser.debugPort: null\n", "Line 3: browser.debugPort cannot be null.")]
    [InlineData("  run.record: out.mp4\n", "Line 3: 'run.record' is not a setting; the settings are ")]
    [InlineData("  recording.size:\n", "Line 3: recording.size has no value; write null for null.")]
    [InlineData("  recording.size: '1280x720'\n  recording.size: 640x480\n", "Line 4: ")]
    public async Task AScriptSettingThatIsRefused_StopsTheLaunch_NamingTheFileAndLine(string settings, string problem)
    {
        bool opened = false;
        using Launch launch = Prepare((_, _) => opened = true);
        string path = launch.Write("refused.yaml", "language: denice-script/1\nsettings:\n" + settings + "run:\n  - call:\n      action: application.stop\n  - end:\n");

        int exit = await launch.RunAsync(script: path);

        exit.Should().Be(1);
        launch.Console.Error.Should().Contain($"DENICE diagnostics script {path}: {problem}");
        opened.Should().BeFalse("a refused script setting ends the launch before any window, recording or update work");
        launch.Console.Output.Should().NotContain("startup event=");
    }

    private static Launch Prepare(Action<StartupOnlineSwitch, IRunControl>? during, bool unreadableFacts = false, Action<RecordingConsole>? atShutdown = null)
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
        t.Use<IRunControl>(new LaunchRunControl());

        // A run with nothing during it never goes Online: its boot show never reaches the thump.
        FakeDesktop.Install(t, FakeDesktop.Create(0, null, during: during ?? (static (_, _) => { }), atShutdown: () => atShutdown?.Invoke(console)));
        if (unreadableFacts)
        {
            t.Use(UnreadableMachineFacts.Create(UnreadableFacts));
        }

        return new Launch(t, console, home);
    }

    /// <summary>One launch's own run control, not yet asked to end, so what one launch asks never shows in another.</summary>
    private sealed class LaunchRunControl : IRunControl
    {
        private volatile bool _endRequested;

        public bool EndRequested => _endRequested;

        public void RequestEnd() => _endRequested = true;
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
        internal Task<int> RunAsync(string? record = null, string? script = null)
        {
            Layer.Settings(s => s.Override(RunSettings.RecordingOutputPath, record)
                .Override(RunSettings.DiagnosticsScript, script));
            return new Program(["gui"]).Run();
        }
    }
}
