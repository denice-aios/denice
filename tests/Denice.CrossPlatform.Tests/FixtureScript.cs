// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Engine;
using Denice.Scripting;
using Denice.Scripting.Run;
using Denice.TestHelpers;
using Denice.Tests.Shared;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The Diagnostics script a native fixture runs on Denice's normal UI, through the launch's own run code
/// (<see cref="LaunchedDiagnostics"/>, a <c>--run.diagnosticsScript</c> launch; Diagnostics run control, "How native tests
/// supply their existing observations"): built before the run through the production action list, with the fixtures' own
/// <c>fixture.wait</c> over the fixture's tasks when it names any, and run as the execution the fixture prepared, when it
/// prepared one. <see cref="Show"/> shows it on the run's screen and <see cref="Timeline"/>'s thump starts it, as the
/// launch does. Its <c>application.stop</c> asks for the desktop's normal shutdown, which finishes the recording; a run that
/// fails asks for it too. Once the desktop has returned, <see cref="Passed"/> ends the run as the launch does and checks it
/// passed. It adds no registration, runner or callback: the fixture's tasks are its own observations.
/// </summary>
internal sealed class FixtureScript : IDisposable
{
    private readonly ScriptProgram _program;
    private readonly Guid? _execution;
    private LaunchedDiagnostics? _launch;
    private IDisposable? _attached;
    private int _started;
    private RunSnapshot? _latest;

    private FixtureScript(ScriptProgram program, Guid? execution)
    {
        _program = program;
        _execution = execution;
    }

    /// <summary>Gets a value indicating whether the boot show's thump has started the script.</summary>
    internal bool Started => Volatile.Read(ref _started) != 0;

    /// <summary>Gets the run's latest snapshot, or <see langword="null"/> before it started.</summary>
    internal RunSnapshot? Latest => Volatile.Read(ref _latest);

    /// <inheritdoc />
    public void Dispose()
    {
        _attached?.Dispose();
        _launch?.Dispose();
    }

    /// <summary>Builds a fixture's script that waits for none of the fixture's tasks, through the production action list.</summary>
    /// <param name="script">The script's YAML.</param>
    /// <returns>The built script, not yet shown or started.</returns>
    internal static FixtureScript Load(string script) => new(ScriptEngine.Create().Load(script), execution: null);

    /// <summary>
    /// Builds a fixture's script: through the production action list with <c>fixture.wait</c> over the fixture's tasks, so
    /// a name it did not make is refused as the script loads.
    /// </summary>
    /// <param name="script">The script's YAML.</param>
    /// <param name="tasks">The fixture's tasks by the names the script waits for.</param>
    /// <param name="clock">The fixture's real clock, which each wait's timeout runs on.</param>
    /// <param name="execution">
    /// The execution the fixture prepared browser audio for before the script started, run through the internal
    /// <see cref="ScriptProgram"/> overload; <see langword="null"/> for a fresh one.
    /// </param>
    /// <returns>The built script, not yet shown or started.</returns>
    internal static FixtureScript Load(string script, IReadOnlyDictionary<string, Task> tasks, TimeProvider clock, Guid? execution = null) =>
        new(ScriptEngine.Create(TestActions.With(FixtureActions.Wait(tasks, clock))).Load(script), execution);

    /// <summary>
    /// Shows the run on the application's screen, as the launch does: the run's screen channel attached to the application,
    /// and Diagnostics' display opened on its screen, which draws each step before it runs.
    /// </summary>
    /// <param name="application">The run's application session, not yet started.</param>
    /// <param name="stage">Logs a fixture stage; it carries the screen channel's lines.</param>
    internal void Show(IApplicationSession application, Action<string> stage)
    {
        ArgumentNullException.ThrowIfNull(application);
        ArgumentNullException.ThrowIfNull(stage);
        _launch = new LaunchedDiagnostics(line => stage("screen channel: " + line), Run);
        _attached = application.Attach(_launch.Channel.Endpoint());
    }

    /// <summary>Makes the run's start timeline, whose boot show's thump starts the script.</summary>
    /// <param name="zero">The lookup clock's timestamp the timeline counts from.</param>
    /// <param name="write">Writes each of the timeline's lines.</param>
    /// <param name="showFinished">Called once the boot show has finished.</param>
    /// <returns>The timeline.</returns>
    internal IStartupTimeline Timeline(long zero, Action<string> write, Action showFinished) => new StartupTimeline(zero, write, showFinished, Start);

    /// <summary>
    /// Ends the run once the desktop has returned, as the launch does (its result lines written to the run output), and
    /// checks the boot show started it and it passed: a script whose stop asked for the shutdown has ended before the desktop
    /// closed.
    /// </summary>
    /// <returns>The run's last snapshot.</returns>
    internal RunSnapshot Passed()
    {
        LaunchedDiagnostics launch = _launch ?? throw new InvalidOperationException("The fixture's script is not shown on a screen.");
        Assert.True(Started, "The boot show never reached its thump, so the script never started.");
        int result = launch.Finish(0);
        RunSnapshot? end = Latest;
        Assert.True(end is not null, "The script never reported a snapshot; the run output's DENICE diagnostics line says why.");
        Assert.True(result == 0 && end.State == StepState.Passed, $"The script did not pass: {end.State} {end.Stage} {end.Reason}; steps: {string.Join(" | ", end.Steps.Select(step => $"{step.Line} {step.Command} {step.State} {step.Reason}"))}");
        return end;
    }

    // The thump: the launch starts the script on its own thread, once.
    private void Start()
    {
        LaunchedDiagnostics launch = _launch ?? throw new InvalidOperationException("The fixture's script is not shown on a screen.");
        Volatile.Write(ref _started, 1);
        launch.Start();
    }

    // The fixture's own part of the run: its built script as its execution, each snapshot kept as the latest before the
    // launch draws it.
    private RunSnapshot Run(Action<RunSnapshot> changed, CancellationToken stopping)
    {
        void Changed(RunSnapshot snapshot)
        {
            Volatile.Write(ref _latest, snapshot);
            changed(snapshot);
        }

        return _execution is { } execution ? _program.Run(Changed, execution, stopping) : _program.Run(Changed, stopping);
    }
}
