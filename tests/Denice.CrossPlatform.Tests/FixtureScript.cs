// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Engine;
using Denice.Engine.Diagnostics;
using Denice.Engine.Messages;
using Denice.Scripting;
using Denice.Scripting.Actions;
using Denice.Scripting.Run;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The Diagnostics script a native fixture runs on Denice's normal UI, as a <c>--run.diagnosticsScript</c> launch runs one
/// (Diagnostics run control, "How native tests supply their existing observations"): built before the run through the
/// production action list, with the fixtures' own <c>fixture.wait</c> over the fixture's tasks when it names any; shown on
/// the run's screen (<see cref="Show"/>: the screen channel attached to the application and Diagnostics' display opened on
/// it); started at the boot show's thump (<see cref="Timeline"/>) on its own thread, the cards' facts sent first and each
/// snapshot drawn by the runner. Its <c>application.stop</c> asks for the desktop's normal shutdown, which finishes the
/// recording; a run that fails asks for it too. Once the desktop has returned, <see cref="Passed"/> stops what is left and
/// checks the run passed. It adds no registration, runner or callback: the fixture's tasks are its own observations.
/// </summary>
internal sealed class FixtureScript : IDisposable
{
    /// <summary>The longest the run may take to end once the desktop has returned, as the launch allows it.</summary>
    private static readonly TimeSpan EndLimit = TimeSpan.FromSeconds(10);

    private readonly ScriptProgram _program;
    private readonly Guid? _execution;
    private readonly CancellationTokenSource _stopping = new();
    private readonly Lock _gate = new();
    private DiagnosticsScreen? _screen;
    private IDisposable? _attached;
    private Task<RunSnapshot>? _run;
    private RunSnapshot? _latest;

    private FixtureScript(ScriptProgram program, Guid? execution)
    {
        _program = program;
        _execution = execution;
    }

    /// <summary>Gets a value indicating whether the boot show's thump has started the script.</summary>
    internal bool Started
    {
        get
        {
            lock (_gate)
            {
                return _run is not null;
            }
        }
    }

    /// <summary>Gets the run's latest snapshot, or <see langword="null"/> before it started.</summary>
    internal RunSnapshot? Latest => Volatile.Read(ref _latest);

    /// <inheritdoc />
    public void Dispose()
    {
        _stopping.Cancel();
        _attached?.Dispose();
        _stopping.Dispose();
    }

    /// <summary>
    /// Builds a fixture's script: through the production action list, with <c>fixture.wait</c> over the fixture's tasks
    /// when it gives any, so a name it did not make is refused as the script loads.
    /// </summary>
    /// <param name="script">The script's YAML.</param>
    /// <param name="tasks">The fixture's tasks by the names the script waits for, or <see langword="null"/> for none.</param>
    /// <param name="execution">
    /// The execution the fixture prepared browser audio for before the script started, run through the internal
    /// <see cref="ScriptProgram"/> overload; <see langword="null"/> for a fresh one.
    /// </param>
    /// <returns>The built script, not yet shown or started.</returns>
    internal static FixtureScript Load(string script, IReadOnlyDictionary<string, Task>? tasks = null, Guid? execution = null)
    {
        ScriptEngine engine = tasks is null ? ScriptEngine.Create() : ScriptEngine.Create(ActionCatalogue.Create().With(FixtureActions.Wait(tasks)));
        return new FixtureScript(engine.Load(script), execution);
    }

    /// <summary>
    /// Shows the run on the application's screen, as the launch does: a screen channel attached to the application, and
    /// Diagnostics' display opened on its screen, which draws each step before it runs.
    /// </summary>
    /// <param name="application">The run's application session, not yet started.</param>
    /// <param name="stage">Logs a fixture stage; it carries the screen channel's lines.</param>
    internal void Show(IApplicationSession application, Action<string> stage)
    {
        ArgumentNullException.ThrowIfNull(application);
        ArgumentNullException.ThrowIfNull(stage);
        ScreenChannel channel = ScreenChannel.Create(ServiceLookup.Get<IRandomGenerator>().NewGuid().ToString("N"), line => stage("screen channel: " + line));
        _attached = application.Attach(channel.Endpoint());
        _screen = DiagnosticsScreen.Create(channel);
        _screen.AttachDisplay();
    }

    /// <summary>Makes the run's start timeline, whose boot show's thump starts the script.</summary>
    /// <param name="zero">The lookup clock's timestamp the timeline counts from.</param>
    /// <param name="write">Writes each of the timeline's lines.</param>
    /// <param name="showFinished">Called once the boot show has finished.</param>
    /// <returns>The timeline.</returns>
    internal IStartupTimeline Timeline(long zero, Action<string> write, Action showFinished) => new StartupTimeline(zero, write, showFinished, Start);

    /// <summary>
    /// Stops what is left of the run once the desktop has returned, and checks the boot show started it and it passed: a
    /// script whose stop asked for the shutdown has ended before the desktop closed.
    /// </summary>
    /// <param name="clock">The fixture's clock, which bounds the run's end.</param>
    /// <returns>The run's last snapshot.</returns>
    internal RunSnapshot Passed(TimeProvider clock)
    {
        _stopping.Cancel();
        Task<RunSnapshot>? run;
        lock (_gate)
        {
            run = _run;
        }

        Assert.True(run is not null, "The boot show never reached its thump, so the script never started.");
        RunSnapshot end = run.WaitAsync(EndLimit, clock).GetAwaiter().GetResult();
        Assert.True(end.State == StepState.Passed, $"The script did not pass: {end.State} {end.Stage} {end.Reason}; steps: {string.Join(" | ", end.Steps.Select(step => $"{step.Line} {step.Command} {step.State} {step.Reason}"))}");
        return end;
    }

    /// <summary>A script run's snapshot as the runner draws it, as the launch draws it.</summary>
    private static DiagnosticsRun Drawn(RunSnapshot snapshot) => new(
        new RunStatus(snapshot.State, snapshot.Stage),
        [.. snapshot.Steps.Select(step => new RunStep(step.Line, step.Command, step.State, step.Stage, step.Reason))]);

    // The thump: the script starts on its own thread, once.
    private void Start()
    {
        DiagnosticsScreen screen = _screen ?? throw new InvalidOperationException("The fixture's script is not shown on a screen.");
        lock (_gate)
        {
            _run ??= Task.Factory.StartNew(() => Run(screen), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }
    }

    // The run: the cards' facts, then the script, each snapshot drawn. A run that fails before it is a script run asks for
    // the normal shutdown, as the launch does.
    private RunSnapshot Run(DiagnosticsScreen screen)
    {
        try
        {
            IMachineFacts machine = ServiceLookup.Get<IMachineFacts>();
            screen.ShowFacts(MachineCardFacts.Read(machine.OperatingSystem, machine.Processor));
            Action<RunSnapshot> changed = snapshot =>
            {
                Volatile.Write(ref _latest, snapshot);
                screen.ShowRun(Drawn(snapshot));
            };
            return _execution is { } execution ? _program.Run(changed, execution, _stopping.Token) : _program.Run(changed, _stopping.Token);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            ServiceLookup.Get<IRunControl>().RequestEnd();
            throw;
        }
    }
}
