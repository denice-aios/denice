// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.CommandLine;
using System.CommandLine.Parsing;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Engine;
using Denice.Engine.Messages;
using Denice.Scripting;
using Denice.Settings;
using Denice.Updates;

namespace Denice.Runtime;

/// <summary>
/// Hosts the entry point for the Denice command-line interface. It is the single composition point: it starts the
/// service lookup with <see cref="Registration.Register"/> and ends it when the command ends, and every handler gets the services it uses from the lookup
/// where it uses them, so console, environment, version, and clock access all run through the owned services. Its commands,
/// <c>version</c>, <c>settings</c> (with <c>sources</c>, <c>set</c>, <c>null</c> and <c>reset</c>), <c>update</c> and
/// <c>gui</c>, are exposed through System.CommandLine. Before any command runs, the features' settings are declared, the
/// command line's settings are attached as the read-only command-line provider, and the Diagnostics provider is attached
/// (a <c>gui</c> run's script settings, prepared once), all before the automatic update check starts. A long-running
/// command runs through <see cref="LongRunningHost"/> (D6), which checks for a newer version every six hours while it runs
/// and ends the session with the restart exit code when one is ready; every other command is one-shot (D5).
/// </summary>
internal sealed class Program
{
    private const string UpdateCommandName = "update";

    // The option that gives a setting an explicit null for this execution, once per setting.
    private const string NullOption = "--settings-null";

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
    /// Makes a run's core-screen channel under a fresh token: the one a <c>gui</c> run attaches to its application server,
    /// and the one a native test fixture's Diagnostics run is shown on (through Denice.TestHelpers).
    /// </summary>
    /// <param name="write">Writes the channel's lines.</param>
    /// <returns>The channel.</returns>
    internal static ScreenChannel NewScreenChannel(Action<string> write) =>
        ScreenChannel.Create(ServiceLookup.Get<IRandomGenerator>().NewGuid().ToString("N"), write);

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

        RuntimeSettings.DeclareSettings(ServiceLookup.Get<ISettingsManager>());
        ScriptProgram? script = null;
        RootCommand root = BuildRootCommand(started, () => script);
        foreach (LongRunningCommand longRunning in _longRunningCommands)
        {
            root.Subcommands.Add(longRunning.Command);
        }

        ParseResult parsed = root.Parse(_args);
        if (!AttachCommandLine(parsed) || !AttachDiagnostics(parsed, out script))
        {
            return 1;
        }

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
    /// The entry point: it runs the app through the service lookup (<see cref="ServiceLookup.Run"/>), which starts it once
    /// with every production registration, delegates every bit of real work to <see cref="Run"/>, which a test drives
    /// inside its own test layer, and however the work ends, returning or throwing, disposes every service production built
    /// (the lookup's own tests prove that), reported by <see cref="ShutdownReport"/>. <see cref="Main"/> is synchronous and
    /// waits for <see cref="Run"/> here, so that disposal runs on the main thread, the one AppKit and the desktop's window
    /// belong to, after the desktop has shut its browser engine down and before .NET hands the exit code back to the host.
    /// <see cref="Main"/> itself is never under test.
    /// </summary>
    /// <param name="args">The command-line arguments.</param>
    /// <returns>The process exit code.</returns>
    private static int Main(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        return ServiceLookup.Run(Registration.Register, () => new Program(args).Run().GetAwaiter().GetResult(), new ShutdownReport());
    }

    // Every command can trigger an update check, so the update-control options and the explicit-null option reach every
    // command, and the gui command takes every other setting the command line may give.
    private static RootCommand BuildRootCommand(long started, Func<ScriptProgram?> script)
    {
        var root = new RootCommand("Denice.");
        foreach (Setting setting in CommandLineSettings().Where(IsUpdateControl))
        {
            root.Options.Add(new Option<string>(OptionName(setting)) { Description = setting.Description, Recursive = true });
        }

        root.Options.Add(new Option<string[]>(NullOption)
        {
            Description = "Give a setting an explicit null for this run; repeat it for each setting.",
            Recursive = true,
        });
        root.Subcommands.Add(BuildVersionCommand());
        root.Subcommands.Add(BuildSettingsCommand());
        root.Subcommands.Add(BuildUpdateCommand());
        root.Subcommands.Add(BuildDesktopCommand(started, script));
        return root;
    }

    /// <summary>
    /// Runs the desktop on the session, then stops the session on every path and waits up to ten seconds for its
    /// server to be released; a teardown failure or timeout is reported and makes the exit nonzero.
    /// </summary>
    private static int RunDesktop(IApplicationSession application, IStartupTimeline startup)
    {
        int result = 1;
        try
        {
            result = ServiceLookup.Get<IPlatformDesktop>().Run(application, startup);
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

    private static Command BuildDesktopCommand(long started, Func<ScriptProgram?> script)
    {
        var command = new Command(LoaderProtocol.BrowserCommand, "Open the DENICE desktop.");
        foreach (Setting setting in CommandLineSettings().Where(setting => !IsUpdateControl(setting)))
        {
            command.Options.Add(new Option<string>(OptionName(setting)) { Description = setting.Description });
        }

        command.SetAction(_ => RunGui(started, script()));
        return command;
    }

    // Every declared setting the command line may give: each is one option, --<setting name>.
    private static IEnumerable<Setting> CommandLineSettings() =>
        ServiceLookup.Get<ISettings>().All.Where(setting => setting.AllowCLI);

    // A setting that controls the update checks every command can trigger: one Updates declares.
    private static bool IsUpdateControl(Setting setting) => UpdateSettings.Declarations.Contains(setting);

    // The command-line option that gives a setting: --<setting name>.
    private static string OptionName(Setting setting) => "--" + setting.Name;

    /// <summary>
    /// Reads the settings the command line gave (<c>--&lt;setting name&gt; &lt;value&gt;</c>, and
    /// <c>--settings-null &lt;setting name&gt;</c> for an explicit null) and attaches them as the read-only command-line
    /// provider, before the command runs and before the update check starts. A refused batch stops the launch: each
    /// refusal, naming its option and why, goes to standard error, and nothing is attached. A command line that does not
    /// parse is left to the command, which reports its errors.
    /// </summary>
    /// <returns><see langword="false"/> when the batch was refused.</returns>
    private static bool AttachCommandLine(ParseResult parsed)
    {
        if (parsed.Errors.Count > 0)
        {
            return true;
        }

        var inputs = new List<SettingInput>();
        foreach (Setting setting in CommandLineSettings())
        {
            string option = OptionName(setting);
            if (parsed.GetResult(option) is OptionResult { Implicit: false } && parsed.GetValue<string>(option) is { } text)
            {
                inputs.Add(new SettingInput(setting.Name, text, option));
            }
        }

        foreach (string name in parsed.GetValue<string[]>(NullOption) ?? [])
        {
            inputs.Add(new SettingInput(name, null, $"{NullOption} {name}"));
        }

        return Refused(SettingInputs.AttachCommandLine(inputs));
    }

    /// <summary>
    /// Attaches the Diagnostics provider before the command runs and before the update check starts: for a <c>gui</c> run
    /// that names a diagnostics script, the script is read and prepared once and its settings are attached; otherwise the
    /// provider is empty. A script or settings that fail stop the launch before any window, recording or update work.
    /// </summary>
    /// <param name="parsed">The parsed command line.</param>
    /// <param name="script">The prepared script, or <see langword="null"/> when the run has none.</param>
    /// <returns><see langword="false"/> when the script or its settings were refused.</returns>
    private static bool AttachDiagnostics(ParseResult parsed, out ScriptProgram? script)
    {
        script = null;
        if (parsed.Errors.Count == 0
            && string.Equals(parsed.CommandResult.Command.Name, LoaderProtocol.BrowserCommand, StringComparison.Ordinal))
        {
            return DiagnosticsLaunch.Prepare(out script);
        }

        return parsed.Errors.Count > 0 || Refused(SettingInputs.AttachDiagnostics([]));
    }

    // Writes each refusal on standard error; true when there was none.
    private static bool Refused(IReadOnlyList<string> problems)
    {
        foreach (string problem in problems)
        {
            ServiceLookup.Get<IConsole>().ErrorWriteLine(problem);
        }

        return problems.Count == 0;
    }

    /// <summary>
    /// Opens the desktop. The core-screen channel is attached to the application server with this run's token, and the
    /// diagnostics script prepared before the command ran, when there is one, is shown and started at the boot show's
    /// thump. The desktop's statistics, and its recording and audio failures, are reported once it closes, and the desktop
    /// shuts down only after that, its browser engine last.
    /// </summary>
    private static int RunGui(long started, ScriptProgram? script)
    {
        ScreenChannel channel = NewScreenChannel(ServiceLookup.Get<IConsole>().ErrorWriteLine);
        using DiagnosticsLaunch? diagnostics = script is null ? null : new DiagnosticsLaunch(channel);
        diagnostics?.Show(script!.Run);

        // The start's timeline writes its lines to the run output, from main (zero) to the screen's ready; the boot show's
        // thump starts the diagnostics run.
        IStartupTimeline startup = ServiceLookup.Get<StartupTimelineMaker>()(started, ServiceLookup.Get<IConsole>().WriteLine, () => diagnostics?.Start());
        try
        {
            IApplicationSession application = ServiceLookup.Get<ApplicationSessionMaker>()(
                address => ServiceLookup.Get<IConsole>().WriteLine($"DENICE interface: {address}"),
                ServiceLookup.Get<IConsole>().ErrorWriteLine);
            using var release = application as IDisposable;
            using IDisposable attached = application.Attach(channel.Endpoint());
            int result = 1;
            try
            {
                result = RunDesktop(application, startup);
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
    /// Builds the <c>settings</c> command and its subcommands: <c>denice settings</c> lists every setting as
    /// <c>name: value (default: x; from: provider)</c> through <see cref="ISettings"/> and <see cref="ISettingsManager"/>,
    /// adding the provider that overrides the saved value when there is one; <c>denice settings sources</c> lists the
    /// providers, highest first; <c>denice settings set &lt;name&gt; &lt;value&gt;</c> saves a value, <c>denice settings
    /// null &lt;name&gt;</c> saves an explicit null, and <c>denice settings reset &lt;name&gt;</c> removes the saved
    /// assignment, each through the manager's validation and writer. A refused name or value prints the reason on standard
    /// error and exits 1.
    /// </summary>
    /// <returns>The configured <c>settings</c> command.</returns>
    private static Command BuildSettingsCommand()
    {
        var command = new Command("settings", "List every setting with its current value, default and source.");
        command.SetAction(_ =>
        {
            foreach (Setting setting in ServiceLookup.Get<ISettings>().All)
            {
                ServiceLookup.Get<IConsole>().WriteLine(Shown(ServiceLookup.Get<ISettingsManager>().Describe(setting)));
            }
        });

        var sources = new Command("sources", "List the settings sources, highest first; an earlier source wins.");
        sources.SetAction(_ =>
        {
            ServiceLookup.Get<IConsole>().WriteLine("Settings sources, highest first (an earlier source wins):");
            foreach (SettingsProviderInfo provider in ServiceLookup.Get<ISettingsManager>().Sources)
            {
                ServiceLookup.Get<IConsole>().WriteLine(provider.Writable ? $"{provider.Name} (writable)" : provider.Name);
            }
        });

        var setName = new Argument<string>("name") { Description = "The setting to change." };
        var setValue = new Argument<string>("value") { Description = "The new value." };
        var set = new Command("set", "Change one setting; the value is checked before anything is written.");
        set.Arguments.Add(setName);
        set.Arguments.Add(setValue);
        set.SetAction(parse => Write(parse.GetValue(setName)!, setting => ServiceLookup.Get<ISettingsManager>().Change(setting, parse.GetValue(setValue)!)));

        var nullName = new Argument<string>("name") { Description = "The setting to set to null." };
        var setNull = new Command("null", "Set one setting to null; the setting must allow null.");
        setNull.Arguments.Add(nullName);
        setNull.SetAction(parse => Write(parse.GetValue(nullName)!, setting => ServiceLookup.Get<ISettingsManager>().Change(setting, null)));

        var resetName = new Argument<string>("name") { Description = "The setting to return to its default." };
        var reset = new Command("reset", "Remove one setting's saved value, so the sources below it answer.");
        reset.Arguments.Add(resetName);
        reset.SetAction(parse => Write(parse.GetValue(resetName)!, setting => ServiceLookup.Get<ISettingsManager>().Reset(setting)));

        command.Subcommands.Add(sources);
        command.Subcommands.Add(set);
        command.Subcommands.Add(setNull);
        command.Subcommands.Add(reset);
        return command;
    }

    // Changes or resets the named setting through the manager and shows it as it now is; an unknown name or a refusal is
    // printed on standard error with exit code 1.
    private static int Write(string name, Func<Setting, Result<SettingValue>> write)
    {
        if (ServiceLookup.Get<ISettings>().Find(name) is not { } setting)
        {
            return Refuse($"'{name}' is not a setting; the settings are {string.Join(", ", ServiceLookup.Get<ISettings>().All.Select(each => each.Name))}.");
        }

        return write(setting).Match(
            value =>
            {
                ServiceLookup.Get<IConsole>().WriteLine(Shown(value));
                return 0;
            },
            problem => Refuse(problem + "."));
    }

    private static int Refuse(string problem)
    {
        ServiceLookup.Get<IConsole>().ErrorWriteLine(problem);
        return 1;
    }

    // One setting as 'denice settings' shows it: name: value (default: x; from: provider), then the provider that
    // overrides the saved value, when there is one.
    private static string Shown(SettingValue value)
    {
        string overridden = value.OverriddenBy is { } by ? $"; overridden by: {by}" : string.Empty;
        return $"{value.Setting.Name}: {Text(value.Setting, value.Value)} (default: {Text(value.Setting, value.Setting.DefaultValue)}; from: {value.From}{overridden})";
    }

    // A value as shown: its text, null as null, and empty text in quotes.
    private static string Text(Setting setting, object? value) => setting.Format(value) switch
    {
        null => "null",
        "" => "\"\"",
        { } text => text,
    };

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

    /// <summary>
    /// Makes <paramref name="longRunning"/> a long-running command: its action runs through <see cref="LongRunningHost"/>,
    /// which checks for a newer version every six hours while it runs (when updates are on), stops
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
