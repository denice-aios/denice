// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.CommandLine;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Engine;
using Denice.Engine.Diagnostics;
using Denice.Engine.Messages;
using Denice.Updates;
using SettingsVersion = Denice.Updates.SettingsVersion;

namespace Denice.Runtime;

/// <summary>
/// Hosts the entry point for the Denice command-line interface. It is the single composition point: it starts the
/// service lookup with <see cref="Registration.Register"/>, and every handler gets the services it uses from the lookup
/// where it uses them, so console, environment, version, and clock access all run through the owned services. Its commands,
/// <c>version</c> and <c>settings</c> (with <c>set</c>, <c>reset</c>, <c>history</c>, and <c>restore</c>), are exposed
/// through System.CommandLine. A long-running command runs through <see cref="LongRunningHost"/> (D6), which checks for a
/// newer version every <c>updates.checkIntervalHours</c> while it runs and ends the session with the restart exit code
/// when one is ready; every other command is one-shot (D5).
/// </summary>
internal sealed class Program
{
    private const string UpdateCommandName = "update";

    private readonly string[] _args;
    private readonly IReadOnlyList<LongRunningCommand> _longRunningCommands;
    private readonly Func<LongRunningHost>? _host;

    /// <summary>
    /// Initializes a new instance of the <see cref="Program"/> class holding the command-line arguments. It is
    /// <c>internal</c> (not private) so <c>Denice.Runtime.Tests</c> can construct it through the
    /// <c>InternalsVisibleTo</c> grant and drive <see cref="Run"/> inside a test layer of the lookup
    /// (program-run-seam: an instantiable internal class; cli-tests-reach-run-via-ivt). <see cref="Main"/> is the
    /// only in-assembly caller.
    /// </summary>
    /// <param name="args">The command-line arguments.</param>
    internal Program(string[] args)
        : this(args, [], null)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="Program"/> class with long-running commands and, optionally, the host
    /// they run in. Only <c>Denice.Runtime.Tests</c> calls it: Denice ships no long-running command yet, so the tests
    /// register their own to prove the host (D6) through <see cref="Run"/>.
    /// </summary>
    /// <param name="args">The command-line arguments.</param>
    /// <param name="longRunningCommands">The long-running commands added to the root command.</param>
    /// <param name="host">Builds the host each long-running command runs in; null for the update checks over GitHub.</param>
    internal Program(string[] args, IReadOnlyList<LongRunningCommand> longRunningCommands, Func<LongRunningHost>? host)
    {
        _args = args;
        _longRunningCommands = longRunningCommands;
        _host = host;
    }

    /// <summary>
    /// Parses the arguments and invokes the matched command; every handler gets its services from the lookup where it uses
    /// them. This is the seam that owns the real work: production runs it in the lookup <see cref="Main"/> started, and a
    /// test runs it inside its own test layer, whose fake environment points at a test directory.
    /// </summary>
    /// <returns>The process exit code.</returns>
    internal async Task<int> Run()
    {
        // The start's time zero: the desktop's startup timeline counts from here, where .NET's Main has handed over.
        long started = ServiceLookup.Get<TimeProvider>().GetTimestamp();

        // Started by the loader: record that this version started, so the loader keeps it and removes older ones.
        LoaderHandshake.Read()?.RecordStarted();

        RootCommand root = BuildRootCommand(started);
        foreach (LongRunningCommand longRunning in _longRunningCommands)
        {
            root.Subcommands.Add(longRunning.Command);
        }

        ParseResult parsed = root.Parse(_args);

        // The update check at every start runs in the background, never delaying the command. A one-shot command does not
        // wait for it: when the command ends the check stops and the next launch tries again (pkg-79dc8dd1e15d,
        // "retry-next-launch"); `denice update` checks in the foreground instead. A long-running command's host also
        // watches it: a newer version it installs (or finds installed) restarts the session as soon as it finishes.
        using var stop = new CancellationTokenSource();
        Task<UpdateOutcome>? startCheck = IsUpdateCommand(parsed) ? null : Task.Run(() => StartCheckAsync(stop.Token), stop.Token);
        foreach (LongRunningCommand longRunning in _longRunningCommands)
        {
            SetLongRunningAction(longRunning, startCheck);
        }

        int exitCode = await parsed.InvokeAsync().ConfigureAwait(false);
        await stop.CancelAsync().ConfigureAwait(false);
        if (startCheck is not null)
        {
            try
            {
                _ = await startCheck.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Stopped with the command; the next launch tries again.
            }
        }

        return exitCode;
    }

    /// <summary>
    /// The entry point: it starts the service lookup once with every production registration and delegates every bit of
    /// real work to <see cref="Run"/>, which a test drives inside its own test layer, so <see cref="Main"/> itself is
    /// never under test.
    /// </summary>
    /// <param name="args">The command-line arguments.</param>
    /// <returns>The process exit code.</returns>
    private static Task<int> Main(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        _ = ServiceLookup.Start(Registration.Register);
        return new Program(args).Run();
    }

    private static RootCommand BuildRootCommand(long started)
    {
        var root = new RootCommand("Denice.");
        root.Subcommands.Add(BuildVersionCommand());
        root.Subcommands.Add(BuildSettingsCommand());
        root.Subcommands.Add(BuildUpdateCommand());
        root.Subcommands.Add(BuildDesktopCommand(started));
        return root;
    }

    /// <summary>
    /// Runs the desktop on the session, then stops the session on every path and waits up to ten seconds for its
    /// server to be released; a teardown failure or timeout is reported and makes the exit nonzero.
    /// </summary>
    private static int RunDesktop(IApplicationSession application, IStartupTimeline startup, SettingsFile settings, string? recordingPath, double? seconds)
    {
        int result = 1;
        try
        {
            result = ServiceLookup.Get<IPlatformDesktop>().Run(application, startup, recordingPath, seconds, ServiceLookup.Get<IRunControl>(), ServiceLookup.Get<TimeProvider>(), settings.ReadBrowserCachePath(), settings.ReadBrowserDebugPort(), settings.ReadBrowserGpuCopyTimeout(), settings.ReadWebEngineGpuOwnProcess(), settings.ReadRecordingSize());
        }
        finally
        {
            application.RequestStop();
            Task stopped = application.Stopped;
            if (Task.WhenAny(stopped, Task.Delay(TimeSpan.FromSeconds(10), ServiceLookup.Get<TimeProvider>())).GetAwaiter().GetResult() != stopped)
            {
                ServiceLookup.Get<IConsole>().ErrorWriteLine("DENICE could not stop its server within ten seconds.");
                result = result == 0 ? 1 : result;
            }
            else if (stopped.Exception is { } failure)
            {
                ServiceLookup.Get<IConsole>().ErrorWriteLine($"DENICE could not stop its server: {failure.InnerException?.Message}");
                result = result == 0 ? 1 : result;
            }
        }

        return result;
    }

    private static Command BuildDesktopCommand(long started)
    {
        var command = new Command(LoaderProtocol.BrowserCommand, "Open the DENICE desktop.");
        var record = new Option<string?>("--record") { Description = "Record the complete window to a new MP4 file." };
        var duration = new Option<double?>("--duration") { Description = "Close after this many seconds and finalize recording." };
        var script = new Option<string?>("--diagnostics-script")
        {
            Description = "Run a diagnostics script once the boot show finishes. With --record, its end stops the recording and closes Denice.",
        };
        command.Options.Add(record);
        command.Options.Add(duration);
        command.Options.Add(script);
        command.SetAction(parse => RunGui(started, parse.GetValue(record), parse.GetValue(duration), parse.GetValue(script)));
        return command;
    }

    /// <summary>
    /// Opens the desktop. The core-screen channel is attached to the application server with this run's token, and a
    /// diagnostics script, when one is given, is read, checked and built before any window: one that fails a gate ends
    /// the launch. The desktop's statistics, and its recording and audio failures, are reported once it closes, and the
    /// desktop shuts down only after that, its browser engine last.
    /// </summary>
    private static int RunGui(long started, string? recordingPath, double? seconds, string? scriptPath)
    {
        if (seconds.HasValue && (!double.IsFinite(seconds.Value) || seconds.Value <= 0))
        {
            ServiceLookup.Get<IConsole>().ErrorWriteLine("--duration must be a positive finite number of seconds.");
            return 1;
        }

        ScreenChannel channel = ScreenChannel.Create(ServiceLookup.Get<IRandomGenerator>().NewGuid().ToString("N"), ServiceLookup.Get<IConsole>().ErrorWriteLine);
        using DiagnosticsLaunch? diagnostics = scriptPath is null ? null : new DiagnosticsLaunch(scriptPath, DiagnosticsScreen.Create(channel), recordingPath is not null);
        if (diagnostics?.Load() == false)
        {
            return 1;
        }

        // The start's timeline writes its lines to the run output, from main (zero) to the screen's ready; the boot show's
        // end starts the diagnostics run.
        IStartupTimeline startup = ServiceLookup.Get<StartupTimelineMaker>()(started, ServiceLookup.Get<IConsole>().WriteLine, () => diagnostics?.Start());
        try
        {
            var settings = new SettingsFile();
            IApplicationSession application = ServiceLookup.Get<ApplicationSessionMaker>()(
                address => ServiceLookup.Get<IConsole>().WriteLine($"DENICE interface: {address}"),
                ServiceLookup.Get<IConsole>().ErrorWriteLine);
            using var release = application as IDisposable;
            using IDisposable attached = application.Attach(channel.Endpoint());
            int result = 1;
            try
            {
                result = RunDesktop(application, startup, settings, recordingPath, seconds);
                if (diagnostics is not null)
                {
                    result = diagnostics.Finish(result);
                }

                result = ReportDesktop(result);
            }
            finally
            {
                result = ShutDownDesktop(result);
            }

            return result;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            startup.Failed();
            ServiceLookup.Get<IConsole>().ErrorWriteLine($"DENICE could not start: {exception.Message}");
            return 1;
        }
    }

    /// <summary>Writes the desktop's statistics, and its recording and audio failures, each of which makes the exit nonzero.</summary>
    private static int ReportDesktop(int result)
    {
        ServiceLookup.Get<IConsole>().WriteLine(ServiceLookup.Get<IPlatformDesktop>().LastFrameStatistics);
        if (ServiceLookup.Get<IPlatformDesktop>().LastRecordingError is { } recordingError)
        {
            ServiceLookup.Get<IConsole>().ErrorWriteLine($"DENICE recording failed: {recordingError}");
            result = result == 0 ? 1 : result;
        }

        return ReportAudioError(result);
    }

    /// <summary>
    /// Shuts the desktop down once the run's results are written, the recording finished and reported: the browser engine's
    /// own shutdown can end the process (Chromium's ten-second teardown watchdog, exit 2, when a busy Mac slows its profile
    /// writes). A browser audio failure the shutdown finds, such as a redirected stream still open, is reported when the run
    /// had none before; it and a window whose release failed make the exit nonzero.
    /// </summary>
    private static int ShutDownDesktop(int result)
    {
        bool audioFailed = ServiceLookup.Get<IPlatformDesktop>().LastAudioError is not null;
        if (ServiceLookup.Get<IPlatformDesktop>().Shutdown() != 0)
        {
            result = result == 0 ? 1 : result;
        }

        return audioFailed ? result : ReportAudioError(result);
    }

    /// <summary>Writes the run's browser audio failure, if any, which makes the exit nonzero.</summary>
    private static int ReportAudioError(int result)
    {
        if (ServiceLookup.Get<IPlatformDesktop>().LastAudioError is { } audioError)
        {
            ServiceLookup.Get<IConsole>().ErrorWriteLine($"DENICE audio failed: {audioError}");
            result = result == 0 ? 1 : result;
        }

        return result;
    }

    /// <summary>
    /// Builds the <c>version</c> command, which prints the three versions this binary was built with
    /// (decision 18): the SemVer (informational), the AssemblyVersion, and the FileVersion.
    /// </summary>
    /// <returns>The configured <c>version</c> command.</returns>
    private static Command BuildVersionCommand()
    {
        var command = new Command("version", "Print the SemVer, AssemblyVersion, and FileVersion this binary was built with.");
        command.SetAction(_ =>
        {
            IBuildInfo buildInfo = ServiceLookup.Get<IBuildInfo>();
            ServiceLookup.Get<IConsole>().WriteLine($"SemVer: {buildInfo.SemVer}");
            ServiceLookup.Get<IConsole>().WriteLine($"AssemblyVersion: {buildInfo.AssemblyVersion}");
            ServiceLookup.Get<IConsole>().WriteLine($"FileVersion: {buildInfo.FileVersion}");
        });
        return command;
    }

    /// <summary>
    /// Builds the <c>settings</c> command and its subcommands, over the per-user <c>settings.yaml</c> Denice owns:
    /// <c>denice settings</c> lists every setting with its current value and default; <c>denice settings set
    /// &lt;name&gt; &lt;value&gt;</c> changes one with validation; <c>denice settings reset &lt;name&gt;</c> returns it
    /// to the default; <c>denice settings history</c> lists the earlier settings that loaded, and <c>denice settings
    /// restore &lt;number&gt;</c> brings one back (Tim, pkg-d4e90c3ce176 broken-settings: "we can revert back to the last
    /// setting that worked and was still close to user preferene."). A refused name, value, version, or settings folder
    /// prints the reason on standard error and exits 1.
    /// </summary>
    /// <returns>The configured <c>settings</c> command.</returns>
    private static Command BuildSettingsCommand()
    {
        var command = new Command("settings", "List every setting with its current value and default.");
        command.SetAction(_ => RunSettings(settings =>
        {
            ServiceLookup.Get<IConsole>().WriteLine($"Settings file: {settings.FilePath}");
            foreach (SettingState state in settings.List())
            {
                ServiceLookup.Get<IConsole>().WriteLine($"{state.Name}: {state.Value} (default: {state.DefaultValue})");
            }
        }));

        var setName = new Argument<string>("name") { Description = "The setting to change." };
        var setValue = new Argument<string>("value") { Description = "The new value." };
        var set = new Command("set", "Change one setting; the value is checked before anything is written.");
        set.Arguments.Add(setName);
        set.Arguments.Add(setValue);
        set.SetAction(parse => RunSettings(settings =>
        {
            SettingState state = settings.Set(parse.GetValue(setName)!, parse.GetValue(setValue)!);
            ServiceLookup.Get<IConsole>().WriteLine($"{state.Name}: {state.Value} (saved to {settings.FilePath})");
        }));

        var resetName = new Argument<string>("name") { Description = "The setting to return to its default." };
        var reset = new Command("reset", "Return one setting to its default.");
        reset.Arguments.Add(resetName);
        reset.SetAction(parse => RunSettings(settings =>
        {
            SettingState state = settings.Reset(parse.GetValue(resetName)!);
            ServiceLookup.Get<IConsole>().WriteLine($"{state.Name}: {state.Value} (the default; saved to {settings.FilePath})");
        }));

        var history = new Command("history", "List the earlier settings that loaded, newest first, to restore one.");
        history.SetAction(_ => RunSettings(settings =>
        {
            ServiceLookup.Get<IConsole>().WriteLine($"Settings history for {settings.FilePath}, newest first (restore one with: denice settings restore <number>):");
            foreach (SettingsVersion version in settings.History())
            {
                ServiceLookup.Get<IConsole>().WriteLine($"{version.Number}  {version.SavedDescription}  {version.SettingsDescription}");
            }
        }));

        var restoreNumber = new Argument<int>("number") { Description = "The version to restore, as 'denice settings history' lists it; 0 is every default." };
        var restore = new Command("restore", "Make an earlier version of the settings the current settings.");
        restore.Arguments.Add(restoreNumber);
        restore.SetAction(parse => RunSettings(settings =>
        {
            SettingsVersion version = settings.Restore(parse.GetValue(restoreNumber));
            ServiceLookup.Get<IConsole>().WriteLine($"Restored settings {version.Description} to {settings.FilePath}");
        }));

        command.Subcommands.Add(set);
        command.Subcommands.Add(reset);
        command.Subcommands.Add(history);
        command.Subcommands.Add(restore);
        return command;
    }

    private static bool IsUpdateCommand(ParseResult parsed) =>
        string.Equals(parsed.CommandResult.Command.Name, UpdateCommandName, StringComparison.Ordinal);

    private static async Task<UpdateOutcome> StartCheckAsync(CancellationToken ct)
    {
        using var updates = new UpdateService();
        return await updates.CheckAndInstallAsync(UpdateRequest.AtStart, null, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Builds the <c>update</c> command: checks now, whatever the off switch says (Tim, pkg-79dc8dd1e15d:
    /// "We'll also add an "update" command to allow the user to manually override."), shows the download's progress, and
    /// installs a newer version for the next launch. It does not restart this command (pkg-189647304b25, "finish once").
    /// </summary>
    /// <returns>The configured <c>update</c> command.</returns>
    private static Command BuildUpdateCommand()
    {
        var command = new Command(UpdateCommandName, "Check for a newer Denice now and install it; it starts the next time you run Denice.");
        command.SetAction((_, ct) => UpdateNowAsync(ct));
        return command;
    }

    private static async Task<int> UpdateNowAsync(CancellationToken ct)
    {
        using var updates = new UpdateService();
        var progress = new ConsoleDownloadProgress();
        UpdateOutcome outcome = await updates.CheckAndInstallAsync(UpdateRequest.Manual, progress, ct).ConfigureAwait(false);
        switch (outcome.Result)
        {
            case UpdateResult.Installed:
                ServiceLookup.Get<IConsole>().WriteLine($"Denice {outcome.Version} is installed. It starts the next time you run Denice.");
                return 0;
            case UpdateResult.NoNewerVersion:
                ServiceLookup.Get<IConsole>().WriteLine($"Denice {ServiceLookup.Get<IBuildInfo>().SemVer} is the newest version on your update channel.");
                return 0;
            case UpdateResult.NotInstalledByLoader:
                ServiceLookup.Get<IConsole>().ErrorWriteLine("This Denice was not started by its loader, so there is nothing to update.");
                return 1;
            case UpdateResult.LocalBuild:
                ServiceLookup.Get<IConsole>().ErrorWriteLine($"Denice {ServiceLookup.Get<IBuildInfo>().SemVer} is a local build; it stays on its own version.");
                return 1;
            default:
                ServiceLookup.Get<IConsole>().ErrorWriteLine($"The update failed: {outcome.Reason}");
                return 1;
        }
    }

    // Runs one settings action over the user's settings file. A refusal the user can fix (an unknown name, an invalid
    // value, a version that does not exist, an unresolvable or unwritable folder) is printed on standard error with exit
    // code 1 instead of a stack trace.
    private static int RunSettings(Action<SettingsFile> action)
    {
        try
        {
            action(new SettingsFile());
            return 0;
        }
        catch (Exception exception) when (exception is InvalidSettingException or InvalidOperationException or IOException
            or UnauthorizedAccessException)
        {
            ServiceLookup.Get<IConsole>().ErrorWriteLine(exception.Message);
            return 1;
        }
    }

    /// <summary>
    /// Makes <paramref name="longRunning"/> a long-running command: its action runs through <see cref="LongRunningHost"/>,
    /// which checks for a newer version every <c>updates.checkIntervalHours</c> while it runs (when updates are on), stops
    /// it once a newer version is installed and ends the session with the restart exit code (D6); when it ends first, its
    /// own exit code wins. The start check counts too: a newer version it installs, or finds installed, restarts the
    /// session once it finishes. This is the one way a command declares itself long-running.
    /// </summary>
    /// <param name="longRunning">The command and what it runs.</param>
    /// <param name="startCheck">The update check at this start, under way in the background; null when none runs.</param>
    private void SetLongRunningAction(LongRunningCommand longRunning, Task<UpdateOutcome>? startCheck) =>
        longRunning.Command.SetAction((parse, ct) => RunLongRunningAsync(startCheck, token => longRunning.Run(parse, token), ct));

    private async Task<int> RunLongRunningAsync(Task<UpdateOutcome>? startCheck, Func<CancellationToken, Task<int>> run, CancellationToken ct)
    {
        if (_host is not null)
        {
            return await _host().RunAsync(run, ct).ConfigureAwait(false);
        }

        using var updates = new UpdateService();
        var loop = new UpdateLoop(updates);
        return await new LongRunningHost(token => loop.RunUntilNewerVersionAsync(startCheck, token)).RunAsync(run, ct).ConfigureAwait(false);
    }
}
