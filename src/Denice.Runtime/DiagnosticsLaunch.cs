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
/// prints the line-numbered error and the launch ends with exit code 1. The run starts at the boot show's thump, on
/// its own thread: the cards' facts are sent and the script runs, each snapshot drawn by the runner. Diagnostics starts
/// closed: the script opens it (<c>diagnostics.open</c>, or a card shown), so a run that never opens it never shows it.
/// Recorded, its <c>end</c> stops the recording and closes Denice; not recorded, Denice stays open, unless the script asks
/// for the application's shutdown (<c>application.stop</c>) or fails: then its run asks for the normal shutdown, recorded
/// or not, and so does the launch when the run fails before it is a script run at all. Once the desktop has returned, the
/// run's result is written to the run output, one line for the run and one per step, and a run that did not pass makes the
/// exit code nonzero. A native test fixture runs its own built script through this same launch
/// (<see cref="Show"/>, through Denice.TestHelpers), so the fixtures exercise this run, not a copy of it.
/// </summary>
internal sealed class DiagnosticsLaunch : IDisposable
{
    /// <summary>The longest the run may take to end once the desktop has returned, on the lookup's clock.</summary>
    internal static readonly TimeSpan EndLimit = TimeSpan.FromSeconds(10);

    private readonly DiagnosticsScreen _screen;
    private readonly CancellationTokenSource _stopping = new();
    private readonly TaskCompletionSource _desktopEnded = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Lock _gate = new();
    private Func<Action<RunSnapshot>, CancellationToken, RunSnapshot>? _program;
    private Task<RunOutcome>? _run;
    private bool _ended;
    private int _disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="DiagnosticsLaunch"/> class, with the core's side of the Diagnostics
    /// display made on the run's screen channel.
    /// </summary>
    /// <param name="channel">The run's screen channel (<see cref="Program.NewScreenChannel"/>).</param>
    internal DiagnosticsLaunch(ScreenChannel channel) => _screen = DiagnosticsScreen.Create(channel);

    /// <inheritdoc />
    /// <remarks>
    /// Ends the launch as <see cref="Finish"/> does, without waiting: a run still going is stopped and the recording it opened
    /// is released, also when the desktop never returned to <see cref="Finish"/> (it threw, or a test fixture failed before
    /// its end). The stop's token source is disposed once the run has ended, since the run's thread still reads it until then.
    /// </remarks>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        End();
        Task<RunOutcome>? run = _run;
        if (run is null || run.IsCompleted)
        {
            _stopping.Dispose();
            return;
        }

        _ = run.ContinueWith(_ => _stopping.Dispose(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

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
            Show(ScriptEngine.Create().Load(text).Run);
            return true;
        }
        catch (Exception error) when (error is ScriptException or IOException or UnauthorizedAccessException)
        {
            ServiceLookup.Get<IConsole>().ErrorWriteLine($"DENICE diagnostics script {full}: {error.Message}");
            return false;
        }
    }

    /// <summary>
    /// Opens Diagnostics' display on the run's screen, which draws each step before it runs, and keeps the built script the
    /// thump starts: <see cref="Load"/>'s, or a native test fixture's, built with its own action list.
    /// </summary>
    /// <param name="program">Runs the built script on the calling thread, each snapshot to the first argument.</param>
    internal void Show(Func<Action<RunSnapshot>, CancellationToken, RunSnapshot> program)
    {
        ArgumentNullException.ThrowIfNull(program);
        _screen.AttachDisplay();
        _program = program;
    }

    /// <summary>Starts the run on its own thread, once; called at the boot show's thump. Nothing starts after the desktop has returned.</summary>
    /// <exception cref="InvalidOperationException">No script is loaded.</exception>
    internal void Start()
    {
        Func<Action<RunSnapshot>, CancellationToken, RunSnapshot> program = _program ?? throw new InvalidOperationException("Diagnostics starts only a loaded script.");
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
        End();
        Task<RunOutcome>? run = _run;
        if (run is null)
        {
            ServiceLookup.Get<IConsole>().ErrorWriteLine("DENICE diagnostics run did not start: the boot show did not reach its thump.");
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

    // Ends the launch, once or again: nothing starts after it, so the run field is final once it returns; the recording's
    // wait for the desktop's end is released and a run still going is stopped.
    private void End()
    {
        lock (_gate)
        {
            _ended = true;
        }

        _desktopEnded.TrySetResult();
        _stopping.Cancel();
    }

    // The run, on its own thread: the cards' facts, then the script, Diagnostics closed until the script opens it. However
    // the run ends (passed, failed, stopped, or something thrown) the recording stops, in the finally around the whole run (Tim: "A
    // failed or stopped run: does the recording still stop?: Always (a finally around the run)"). The recording stops
    // once: when the script's own finish has stopped it, the finally's stop does nothing.
    private RunOutcome Run(Func<Action<RunSnapshot>, CancellationToken, RunSnapshot> program)
    {
        ServiceLookup.Get<RunRecording>().Open(ServiceLookup.Get<ISettings>().Read(RunSettings.Record) is not null, _desktopEnded.Task);
        try
        {
            RunOutcome outcome;
            try
            {
                IMachineFacts machine = ServiceLookup.Get<IMachineFacts>();
                _screen.ShowFacts(MachineCardFacts.Read(machine.OperatingSystem, machine.Processor));
                outcome = RunOutcome.Ended(program(snapshot => _screen.ShowRun(Drawn(snapshot)), _stopping.Token));
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                outcome = RunOutcome.Faulted(error.Message);
            }

            // Written as soon as the run has ended, before its stop closes a recorded run's desktop: should the browser's
            // shutdown end the process, why the run ended is already in the run output.
            Write(outcome);

            // Failed before or outside the script's own run (the cards' facts, or what its finish threw): the launch asks for
            // the normal shutdown all the same, recorded or not, once why is written.
            if (outcome.Problem is not null)
            {
                ServiceLookup.Get<IRunControl>().RequestEnd();
            }

            return outcome;
        }
        finally
        {
            ServiceLookup.Get<IRunRecorder>().StopAsync().GetAwaiter().GetResult();
        }
    }

    /// <summary>How the run ended: its last snapshot, or the problem that kept it from one, as the error line words it.</summary>
    private sealed record RunOutcome(RunSnapshot? Snapshot, string? Problem)
    {
        internal static RunOutcome Ended(RunSnapshot snapshot) => new(snapshot, null);

        internal static RunOutcome Faulted(string reason) => new(null, "run failed: " + reason);
    }
}
