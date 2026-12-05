// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Denice.Abstractions.Contracts;
using Denice.Engine.Diagnostics;
using Denice.Engine.Messages;
using Denice.Scripting;
using Denice.Scripting.Run;

namespace Denice.Runtime;

/// <summary>
/// A diagnostics script launched with <c>denice gui --diagnostics-script &lt;path&gt;</c> (Tim: "Diagnostic scripts must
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
    /// The longest Diagnostics may take to open once the run starts, on the injected clock. The screen is ready before the
    /// boot show finishes, and opening is its warm-up and slide, about a second; ten covers a slow machine.
    /// </summary>
    internal static readonly TimeSpan OpenLimit = TimeSpan.FromSeconds(10);

    /// <summary>The longest the run may take to end once the desktop has returned, on the injected clock.</summary>
    internal static readonly TimeSpan EndLimit = TimeSpan.FromSeconds(10);

    private readonly ISystemServices _services;
    private readonly string _path;
    private readonly DiagnosticsScreen _screen;
    private readonly IRunControl? _recorded;
    private readonly CancellationTokenSource _stopping = new();
    private readonly TaskCompletionSource _desktopEnded = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Lock _gate = new();
    private ScriptProgram? _program;
    private Task<RunOutcome>? _run;
    private bool _ended;

    /// <summary>Initializes a new instance of the <see cref="DiagnosticsLaunch"/> class.</summary>
    /// <param name="services">The container: the console, the file reader, the environment, the clock and the machine facts.</param>
    /// <param name="path">The script's path, as given on the command line.</param>
    /// <param name="screen">The core's side of the Diagnostics display.</param>
    /// <param name="recorded">Ends the desktop run when the script ends it; null when the run is not recorded.</param>
    internal DiagnosticsLaunch(ISystemServices services, string path, DiagnosticsScreen screen, IRunControl? recorded)
    {
        _services = services;
        _path = path;
        _screen = screen;
        _recorded = recorded;
    }

    /// <inheritdoc />
    public void Dispose() => _stopping.Dispose();

    /// <summary>
    /// Reads the script once, relative to the current directory, and loads it: the four gates, then the build. A failure
    /// is written to standard error as <c>DENICE diagnostics script &lt;path&gt;: &lt;error&gt;</c>, the error naming the line.
    /// </summary>
    /// <returns><see langword="true"/> when the script is built and ready to run.</returns>
    internal bool Load()
    {
        string full = Path.GetFullPath(_path, _services.Environment.GetCurrentDirectory());
        try
        {
            string text = _services.FileSystem.GetFileReader().ReadAllText(full);
            _program = ScriptEngine.Create(DiagnosticsDisplay.Create(_screen), NoScriptFacts.Instance, _services.Clock).Load(text);
            return true;
        }
        catch (Exception error) when (error is ScriptException or IOException or UnauthorizedAccessException)
        {
            _services.Console.ErrorWriteLine($"DENICE diagnostics script {full}: {error.Message}");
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
    /// still going is stopped. Waits for the run to end, writes its result, and gives the exit code.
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
            _services.Console.ErrorWriteLine("DENICE diagnostics run did not start: the boot show did not finish.");
            return Failed(desktopResult);
        }

        RunOutcome outcome;
        try
        {
            outcome = run.WaitAsync(EndLimit, _services.Clock).GetAwaiter().GetResult();
        }
        catch (TimeoutException)
        {
            _services.Console.ErrorWriteLine($"DENICE diagnostics run did not end within {EndLimit.TotalSeconds:0} seconds of the desktop closing.");
            return Failed(desktopResult);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // The run's own thread turns what it throws into an outcome; this is what escaped even that (its finally).
            outcome = RunOutcome.Faulted(error.Message);
        }

        if (outcome.Problem is { } problem)
        {
            _services.Console.ErrorWriteLine($"DENICE diagnostics {problem}");
            return Failed(desktopResult);
        }

        RunSnapshot snapshot = outcome.Snapshot!;
        foreach (StepSnapshot step in snapshot.Steps)
        {
            _services.Console.WriteLine($"diagnostics step line={step.Line} turn={step.Turn} state={step.State} command={Quoted(step.Command)}{ReasonText(step.Reason)}");
        }

        _services.Console.WriteLine($"diagnostics run state={snapshot.State} stage={Quoted(snapshot.Stage)}{ReasonText(snapshot.Reason)}");
        return snapshot.State == StepState.Passed ? desktopResult : Failed(desktopResult);
    }

    private static int Failed(int desktopResult) => desktopResult == 0 ? 1 : desktopResult;

    private static string Quoted(string text) => "\"" + JsonEncodedText.Encode(text).ToString() + "\"";

    private static string ReasonText(string? reason) => reason is null ? string.Empty : " reason=" + Quoted(reason);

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
        IRunRecorder recording = RunRecording.Create(_recorded, _desktopEnded.Task);
        try
        {
            return Open() ?? RunOutcome.Ended(program.Run(recording, snapshot => _screen.ShowRun(Drawn(snapshot)), _stopping.Token));
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return RunOutcome.Faulted(error.Message);
        }
        finally
        {
            recording.StopAsync().GetAwaiter().GetResult();
        }
    }

    // Sends the cards' facts and opens Diagnostics; returns why it did not open, or null once it is open.
    private RunOutcome? Open()
    {
        try
        {
            IMachineFacts machine = _services.MachineFacts;
            _screen.ShowFacts(MachineCardFacts.Read(machine.OperatingSystem, machine.Processor));
            _screen.OpenAsync(_stopping.Token).WaitAsync(OpenLimit, _services.Clock, _stopping.Token).GetAwaiter().GetResult();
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
