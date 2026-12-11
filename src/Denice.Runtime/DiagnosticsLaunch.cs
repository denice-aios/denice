// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Engine;
using Denice.Engine.Diagnostics;
using Denice.Engine.Messages;
using Denice.Scripting;
using Denice.Scripting.Run;

namespace Denice.Runtime;

/// <summary>
/// A diagnostics script launched with <c>denice gui --run.diagnosticsScript &lt;path&gt;</c> (the <c>run.diagnosticsScript</c> setting) (Tim: "Diagnostic scripts must
/// be cli launched for now.  So it would be a command line param to load it so it can't be hijacked until we have
/// security."). Before any window: the file is read once and passes the four gates, and its tree is built; a failure
/// prints the line-numbered error and the launch ends with exit code 1. The run starts when the boot show finishes, on
/// its own thread: the cards' facts are sent, Diagnostics opens, and the script runs, each snapshot drawn by the runner.
/// Recorded, its <c>end</c> stops the recording and closes Denice; not recorded, Denice stays open. Once the desktop has
/// returned, the run's result is written to the run output, one line for the run and one per step, and a run that did
/// not pass makes the exit code nonzero.
/// </summary>
internal sealed class DiagnosticsLaunch : IDisposable
{
    /// <summary>
    /// The longest Diagnostics may take to open once the run starts, on the lookup's clock. The screen is ready before the
    /// boot show finishes, and opening is its warm-up and slide, about a second; ten covers a slow machine.
    /// </summary>
    internal static readonly TimeSpan OpenLimit = TimeSpan.FromSeconds(10);

    /// <summary>The longest the run may take to end once the desktop has returned, on the lookup's clock.</summary>
    internal static readonly TimeSpan EndLimit = TimeSpan.FromSeconds(10);

    private readonly DiagnosticsScreen _screen;
    private readonly CancellationTokenSource _stopping = new();
    private readonly TaskCompletionSource _desktopEnded = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Lock _gate = new();
    private ScriptProgram? _program;
    private Task<RunOutcome>? _run;
    private bool _ended;

    /// <summary>Initializes a new instance of the <see cref="DiagnosticsLaunch"/> class.</summary>
    /// <param name="screen">The core's side of the Diagnostics display.</param>
    internal DiagnosticsLaunch(DiagnosticsScreen screen) => _screen = screen;

    /// <inheritdoc />
    public void Dispose() => _stopping.Dispose();

    /// <summary>
    /// Reads the script once, relative to the current directory, and loads it: the four gates, then the build. A failure
    /// is written to standard error as <c>DENICE diagnostics script &lt;path&gt;: &lt;error&gt;</c>, the error naming the line.
    /// </summary>
    /// <returns><see langword="true"/> when the script is built and ready to run.</returns>
    /// <exception cref="InvalidOperationException">No script is named in the <c>run.diagnosticsScript</c> setting.</exception>
    internal bool Load()
    {
        string path = ServiceLookup.Get<ISettings>().Read(RunSettings.DiagnosticsScript)
            ?? throw new InvalidOperationException("Diagnostics loads only a script run.diagnosticsScript names.");
        string full = Path.GetFullPath(path, ServiceLookup.Get<IEnvironment>().GetCurrentDirectory());
        try
        {
            string text = ServiceLookup.Get<IFileReader>().ReadAllText(full);
            _screen.AttachDisplay();
            _program = ScriptEngine.Create().Load(text);
            return true;
        }
        catch (Exception error) when (error is ScriptException or IOException or UnauthorizedAccessException)
        {
            ServiceLookup.Get<IConsole>().ErrorWriteLine($"DENICE diagnostics script {full}: {error.Message}");
            return false;
        }
    }

    /// <summary>Starts the run on its own thread, once; called when the boot show finishes. Nothing starts after the desktop has returned.</summary>
    /// <exception cref="InvalidOperationException">No script is loaded.</exception>
    internal void Start()
    {
        ScriptProgram program = _program ?? throw new InvalidOperationException("Diagnostics starts only a loaded script.");
        lock (_gate)
        {
            if (_run is not null || _ended)
            {
                return;
            }

            _run = Task.Factory.StartNew(() => Run(program), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }
    }

    /// <summary>
    /// Ends the launch once the desktop has returned: the recording is finished, so a recorded run's stop completes; a run
    /// still going is stopped. Waits for the run to end (its result is written as it ends) and gives the exit code.
    /// </summary>
    /// <param name="desktopResult">The desktop's exit code.</param>
    /// <returns>The desktop's exit code, made nonzero when the run did not pass.</returns>
    internal int Finish(int desktopResult)
    {
        Task<RunOutcome>? run;
        lock (_gate)
        {
            _ended = true;
            run = _run;
        }

        _desktopEnded.TrySetResult();
        _stopping.Cancel();
        if (run is null)
        {
            ServiceLookup.Get<IConsole>().ErrorWriteLine("DENICE diagnostics run did not start: the boot show did not finish.");
            return Failed(desktopResult);
        }

        RunOutcome outcome;
        try
        {
            outcome = run.WaitAsync(EndLimit, ServiceLookup.Get<TimeProvider>()).GetAwaiter().GetResult();
        }
        catch (TimeoutException)
        {
            ServiceLookup.Get<IConsole>().ErrorWriteLine($"DENICE diagnostics run did not end within {EndLimit.TotalSeconds:0} seconds of the desktop closing.");
            return Failed(desktopResult);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // The run's own thread turns what it throws into an outcome and writes it; this is what escaped even that (its
            // finally), written here.
            outcome = RunOutcome.Faulted(error.Message);
            Write(outcome);
        }

        return outcome.Problem is null && outcome.Snapshot!.State == StepState.Passed ? desktopResult : Failed(desktopResult);
    }

    // Writes how the run ended: the problem that kept it from a snapshot, or one line per step and one for the run.
    private static void Write(RunOutcome outcome)
    {
        if (outcome.Problem is { } problem)
        {
            ServiceLookup.Get<IConsole>().ErrorWriteLine($"DENICE diagnostics {problem}");
            return;
        }

        RunSnapshot snapshot = outcome.Snapshot!;
        foreach (StepSnapshot step in snapshot.Steps)
        {
            ServiceLookup.Get<IConsole>().WriteLine($"diagnostics step line={step.Line} turn={step.Turn} state={step.State}{TimeText("start-ms", step.Started)}{TimeText("end-ms", step.Ended)} command={RunOutputText.Quoted(step.Command)}{ReasonText(step.Reason)}");
        }

        ServiceLookup.Get<IConsole>().WriteLine($"diagnostics run state={snapshot.State} stage={RunOutputText.Quoted(snapshot.Stage)}{ReasonText(snapshot.Reason)}");
    }

    private static int Failed(int desktopResult) => desktopResult == 0 ? 1 : desktopResult;

    // A step's start or end on the run's clock, as its status and startup lines count; nothing for a moment it never reached.
    private static string TimeText(string name, long? timestamp) => timestamp is { } at
        ? string.Create(CultureInfo.InvariantCulture, $" {name}={ServiceLookup.Get<IRunClock>().MillisecondsAt(at)}")
        : string.Empty;

    private static string ReasonText(string? reason) => reason is null ? string.Empty : " reason=" + RunOutputText.Quoted(reason);

    // The run's snapshot as the runner panel draws it.
    private static DiagnosticsRun Drawn(RunSnapshot snapshot) => new(
        new RunStatus(snapshot.State, snapshot.Stage),
        [.. snapshot.Steps.Select(step => new RunStep(step.Line, step.Command, step.State, step.Stage, step.Reason))]);

    // The run, on its own thread: the cards' facts, Diagnostics opened, then the script. However the run ends (passed,
    // failed, stopped, not opened, or something thrown) the recording stops, in the finally around the whole run (Tim: "A
    // failed or stopped run: does the recording still stop?: Always (a finally around the run)"). The recording stops
    // once: when the script's own finish has stopped it, the finally's stop does nothing.
    private RunOutcome Run(ScriptProgram program)
    {
        ServiceLookup.Get<RunRecording>().Open(ServiceLookup.Get<ISettings>().Read(RunSettings.Record) is not null, _desktopEnded.Task);
        try
        {
            RunOutcome outcome;
            try
            {
                outcome = Open() ?? RunOutcome.Ended(program.Run(snapshot => _screen.ShowRun(Drawn(snapshot)), _stopping.Token));
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                outcome = RunOutcome.Faulted(error.Message);
            }

            // Written as soon as the run has ended, before its stop closes a recorded run's desktop: should the browser's
            // shutdown end the process, why the run ended is already in the run output.
            Write(outcome);
            return outcome;
        }
        finally
        {
            ServiceLookup.Get<IRunRecorder>().StopAsync().GetAwaiter().GetResult();
        }
    }

    // Sends the cards' facts and opens Diagnostics; returns why it did not open, or null once it is open.
    private RunOutcome? Open()
    {
        try
        {
            IMachineFacts machine = ServiceLookup.Get<IMachineFacts>();
            _screen.ShowFacts(MachineCardFacts.Read(machine.OperatingSystem, machine.Processor));
            _screen.OpenAsync(_stopping.Token).WaitAsync(OpenLimit, ServiceLookup.Get<TimeProvider>(), _stopping.Token).GetAwaiter().GetResult();
            return null;
        }
        catch (TimeoutException)
        {
            return RunOutcome.NotOpened($"Diagnostics did not open within {OpenLimit.TotalSeconds:0} seconds.");
        }
        catch (Exception error) when (error is OperationCanceledException or MessageException)
        {
            return RunOutcome.NotOpened(error.Message);
        }
    }

    /// <summary>How the run ended: its last snapshot, or the problem that kept it from one, as the error line words it.</summary>
    private sealed record RunOutcome(RunSnapshot? Snapshot, string? Problem)
    {
        internal static RunOutcome Ended(RunSnapshot snapshot) => new(snapshot, null);

        internal static RunOutcome NotOpened(string reason) => new(null, "could not open: " + reason);

        internal static RunOutcome Faulted(string reason) => new(null, "run failed: " + reason);
    }
}
