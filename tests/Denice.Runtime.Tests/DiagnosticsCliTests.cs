// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Denice.Abstractions.Contracts;
using Denice.TestHelpers;
using FluentAssertions;
using Xunit;

namespace Denice.Runtime.Tests;

/// <summary>
/// The <c>gui --diagnostics-script &lt;path&gt;</c> option: the script is read once and passes the four gates before any
/// window, a failure names the file and the line and ends the launch with exit code 1 without opening the desktop, a
/// relative path is read from the current directory, and the run starts only when the boot show finishes.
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
        Launch launch = Prepare((_, _) => opened = true);
        string path = launch.Write("broken.yaml", "language: denice-script/1\nrun:\n  - call:\n      action: diagnostics.show\n      with: { card: os }\n");

        int exit = await launch.RunAsync("gui", "--record", "out.mp4", "--diagnostics-script", path);

        exit.Should().Be(1);
        launch.Console.Error.Should().Contain($"DENICE diagnostics script {path}: Line ");
        opened.Should().BeFalse("a script that fails a gate ends the launch before any window");
        launch.Console.Output.Should().NotContain("startup event=", "the start's timeline begins only once the script is loaded");
    }

    [Fact]
    public async Task AMissingScript_IsNamedOnStandardError_AndNeverOpensTheDesktop()
    {
        bool opened = false;
        Launch launch = Prepare((_, _) => opened = true);
        string path = Path.Combine(launch.Home, "missing.yaml");

        int exit = await launch.RunAsync("gui", "--diagnostics-script", path);

        exit.Should().Be(1);
        launch.Console.Error.Should().Contain($"DENICE diagnostics script {path}: ");
        opened.Should().BeFalse();
    }

    [Fact]
    public async Task ARelativePath_IsReadFromTheCurrentDirectory_AndTheRunWaitsForTheBootShow()
    {
        Launch launch = Prepare(null);
        _ = launch.Write("show.yaml", YourScript);

        int exit = await launch.RunAsync("gui", "--record", "out.mp4", "--diagnostics-script", "show.yaml");

        exit.Should().Be(1, "the boot show never finished, so the run never started");
        launch.Console.Error.Should().NotContain("DENICE diagnostics script", "the relative path was read and loaded");
        launch.Console.Error.Should().Contain("DENICE diagnostics run did not start: the boot show did not finish.");
    }

    [Fact]
    public async Task ARunStartedByTheBootShow_IsStoppedWhenTheDesktopCloses_AndTheExitIsNonzero()
    {
        Launch launch = Prepare((startup, _) => startup.ShowFinished());
        string path = launch.Write("show.yaml", YourScript);

        int exit = await launch.RunAsync("gui", "--diagnostics-script", path);

        exit.Should().Be(1, "no screen opened Diagnostics before the desktop closed");
        launch.Console.Output.Should().Contain("startup event=show-finished ms=");
        launch.Console.Error.Should().Contain("DENICE diagnostics could not open: ");
    }

    [Fact]
    public async Task ARecordedRunWhoseFactsCannotBeRead_StopsTheRecording_AndReportsTheRunFailed()
    {
        bool endRequested = false;
        Launch launch = Prepare(
            (startup, control) =>
            {
                startup.ShowFinished();
                endRequested = SpinWait.SpinUntil(() => control.EndRequested, TimeSpan.FromSeconds(10));
            },
            unreadableFacts: true);
        string path = launch.Write("show.yaml", YourScript);

        int exit = await launch.RunAsync("gui", "--record", "out.mp4", "--diagnostics-script", path);

        exit.Should().Be(1, "the run failed");
        endRequested.Should().BeTrue("a run that fails still stops its recording, which ends the recorded desktop run");
        launch.Console.Error.Should().Contain($"DENICE diagnostics run failed: {UnreadableFacts}");
        launch.Console.Error.Should().NotContain("DENICE could not start", "the desktop started; the diagnostics run failed");
        launch.Console.Output.Should().NotContain("startup event=failed");
    }

    [Fact]
    public async Task WithoutAScript_TheDesktopRunsAsBefore()
    {
        Launch launch = Prepare((startup, _) => startup.ShowFinished());

        int exit = await launch.RunAsync("gui", "--duration", "1");

        exit.Should().Be(0, launch.Console.Error);
        launch.Console.Output.Should().NotContain("diagnostics run");
    }

    private static Launch Prepare(Action<IStartupTimeline, IRunControl>? during, bool unreadableFacts = false)
    {
        var console = new RecordingConsole();
        SystemServicesBuilder builder = SystemServicesBuilder.Real().SimulateFileSystem();
        string home = builder.Build().FileSystem.GetDirectoryWriter().CreateTempSubdirectory("denice-diagnostics-cli-");
        builder.With(FakeEnvironment.Create(
            home: home,
            currentDirectory: home,
            variables: new Dictionary<string, string>(StringComparer.Ordinal) { ["LOCALAPPDATA"] = home }));
        builder.With(console.Console);
        builder.OnPlatform().With(FakeDesktop.Create(0, null, during: during));
        if (unreadableFacts)
        {
            builder.With(UnreadableMachineFacts.Create(UnreadableFacts));
        }

        return new Launch(builder.Build(), console, home);
    }

    /// <summary>One launch's services, console and home folder (also its current directory).</summary>
    private sealed record Launch(ISystemServices Services, RecordingConsole Console, string Home)
    {
        internal string Write(string name, string text)
        {
            string path = Path.Combine(Home, name);
            Services.FileSystem.GetFileWriter().WriteAllText(path, text);
            return path;
        }

        internal Task<int> RunAsync(params string[] arguments) => new Program(arguments).Run(Services);
    }
}
