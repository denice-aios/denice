// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Denice.Abstractions.Contracts;
using Denice.Abstractions.Ownership;
using Denice.Composition;
using Denice.Scripting.Values;

namespace Denice.Scripting.Run;

/// <summary>
/// One run of a built script, as its tree reports it: every step's records and the run's own state, moved only by the
/// six-state model, and a new snapshot to the observer after every change. The tree calls these members on the run's
/// own thread (so they are public on this internal type, for the tree to reach): each step is <see cref="Begin"/> then
/// its construct, wrapped so <see cref="Fail"/> runs if either throws, then <see cref="Leave"/>; the whole run in
/// <see cref="Fault"/> if a step failed or was stopped, and always <see cref="Finish"/>, which asks for the application's
/// normal shutdown when the script asked for it (<c>application.stop</c>) or failed, then stops the recording. It also holds
/// the execution's own data, fresh for every run of the same built script and never registered: its identifier, its named
/// timing marks, the components' recovery watches and what it owns of the browser's operations; the actions that use them
/// get the run from the executor.
/// </summary>
internal sealed class ScriptRun
{
    /// <summary>The run's stage before it starts.</summary>
    internal const string NotStarted = "Not started";

    /// <summary>The stage while the recording is being stopped.</summary>
    internal const string StoppingTheRecording = "Stopping the recording";

    private readonly List<StepRecord> _records;
    private readonly Dictionary<StepPlan, StepRecord> _current;
    private readonly Action<RunSnapshot> _changed;
    private readonly Dictionary<string, long> _marks = new(StringComparer.Ordinal);
    private readonly Dictionary<string, RecoveryWatch> _watches = new(StringComparer.Ordinal);
    private IDisposable? _browser;
    private StepState _state = StepState.Waiting;
    private string _stage = NotStarted;
    private string? _reason;
    private bool _ending;
    private bool _stopRequested;

    /// <summary>Initializes a new instance of the <see cref="ScriptRun"/> class: every step Waiting.</summary>
    /// <param name="plans">The script's steps.</param>
    /// <param name="changed">Receives a snapshot after every change, on the run's thread.</param>
    /// <param name="execution">The execution's identifier.</param>
    /// <param name="stopping">Stops the run.</param>
    internal ScriptRun(IReadOnlyList<StepPlan> plans, Action<RunSnapshot> changed, Guid execution, CancellationToken stopping)
    {
        _records = [.. StepPlan.InScriptOrder(plans).Select(plan => new StepRecord(plan, 1))];
        _current = _records.ToDictionary(record => record.Plan);
        _changed = changed;
        Stopping = stopping;
        Execution = execution;
    }

    /// <summary>Gets the token that stops the run; an action's wait ends when it is cancelled.</summary>
    public CancellationToken Stopping { get; }

    /// <summary>Gets the execution's identifier, which its browser operations carry.</summary>
    internal Guid Execution { get; }

    /// <summary>Gets a value indicating whether the execution already owns its browser operations (<see cref="OwnBrowser"/>).</summary>
    internal bool OwnsBrowser => _browser is not null;

    /// <summary>Gets a value indicating whether the script asked for the application's normal shutdown.</summary>
    internal bool StopRequested => _stopRequested;

    /// <summary>
    /// Reads a fact the script names from the facts the lookup gives at the moment of the read, as its value.
    /// </summary>
    /// <param name="name">The fact's name, known to the facts at gate 3.</param>
    /// <returns>The fact's value.</returns>
    /// <exception cref="ScriptStepException">The fact is Unknown; the message gives its reason.</exception>
    public static ScriptValue Fact(string name) => FactReading.ValueOf(ServiceLookup.Get<IScriptFacts>().Read(name), name);

    /// <summary>Starts the run: reports every step Waiting, then the run is Running.</summary>
    public void Start()
    {
        Publish();
        _state = RunStates.Move(_state, StepState.Running);
    }

    /// <summary>
    /// Starts a step: it is Running with its stage, and the step goes on only once the Diagnostics screen has drawn it
    /// Running, so whatever the step does to the page comes after the page shows it (Tim: "I DO NOT expect to see the
    /// page become not responsibe until AFTER we have advanced to the crash."), unless Denice is Degraded: while any part
    /// is Down (<see cref="IStatus.AnyDown"/>, what the orb reads) the step is recorded and published but goes on without
    /// waiting, and a part going Down while the step waits releases that wait (<see cref="Drawn"/>). A step that already
    /// ran (a loop's next turn) starts as a new record, listed after every record that has started or been skipped, so the
    /// list reads in the order things happened.
    /// </summary>
    /// <param name="plan">The step.</param>
    /// <exception cref="OperationCanceledException">The run was stopped; before the step started, it stays Waiting.</exception>
    public void Begin(StepPlan plan)
    {
        Stopping.ThrowIfCancellationRequested();
        StepRecord record = ThisTurn(plan);
        record.Move(StepState.Running, plan.Words.Stage, reason: null);
        _stage = plan.Words.Stage;
        Publish();
        Drawn();
    }

    /// <summary>
    /// Ends a step that returned: it Passed. After <see cref="End"/> it stays Running until the recording has stopped.
    /// </summary>
    /// <param name="plan">The step.</param>
    public void Leave(StepPlan plan)
    {
        StepRecord record = _current[plan];
        if (_ending || record.State != StepState.Running)
        {
            return;
        }

        record.Move(StepState.Passed, plan.Words.Done, reason: null);
        _stage = plan.Words.Done;
        Publish();
    }

    /// <summary>Ends a step that threw: it Failed with the reason, or Stopped when the run was stopped.</summary>
    /// <param name="plan">The step.</param>
    /// <param name="error">What it threw.</param>
    public void Fail(StepPlan plan, Exception error)
    {
        StepRecord record = _current[plan];
        if (record.State == StepState.Running)
        {
            record.Move(EndedBy(error), plan.Words.Stage, ReasonFor(error));
            Publish();
        }
    }

    /// <summary>
    /// Skips the steps of a branch not taken, and every step inside it. A step that already ran or was skipped (a loop's
    /// earlier turn) is skipped as a new record for this turn, the same way <see cref="Begin"/> starts one.
    /// </summary>
    /// <param name="plans">The branch's steps.</param>
    public void Skip(StepPlan[] plans)
    {
        foreach (StepPlan plan in StepPlan.InScriptOrder(plans))
        {
            ThisTurn(plan).Move(StepState.Skipped, string.Empty, reason: null);
        }

        Publish();
    }

    /// <summary>Starts a loop's next turn.</summary>
    /// <exception cref="OperationCanceledException">The run was stopped.</exception>
    public void NextTurn() => Stopping.ThrowIfCancellationRequested();

    /// <summary>
    /// Ends the run from its <c>end</c> step: the steps running now stay Running until the recording has stopped.
    /// </summary>
    public void End() => _ending = true;

    /// <summary>Marks the run Failed, or Stopped when it was stopped, because a step threw.</summary>
    /// <param name="error">What the step threw.</param>
    public void Fault(Exception error)
    {
        _state = RunStates.Move(_state, EndedBy(error));
        _reason = ReasonFor(error);
        _stage = StoppingTheRecording;
        Publish();
    }

    /// <summary>
    /// Finishes the run, always: when the script asked for the application's shutdown (<c>application.stop</c>, then
    /// <c>end</c>) or failed, asks for the normal shutdown (<see cref="IRunControl.RequestEnd"/>) first, and nothing runs
    /// after that request; then stops the recording, then the steps still running Pass (or Fail when the recording did not
    /// stop), every step never reached is Skipped, the run's stage says how it ended, and the execution lets go of what it
    /// holds. A run that reached its <c>end</c> already Passed: the shutdown's own cancellation cannot make it Stopped.
    /// </summary>
    public void Finish()
    {
        try
        {
            if (_stopRequested || _state == StepState.Failed)
            {
                ServiceLookup.Get<IRunControl>().RequestEnd();
            }

            string? notStopped = StopRecording();
            if (_state == StepState.Running)
            {
                StepState ended = notStopped is null ? StepState.Passed : StepState.Failed;
                foreach (StepRecord record in _records.Where(record => record.State == StepState.Running))
                {
                    record.Move(ended, record.Plan.Words.Done, notStopped);
                }

                _state = RunStates.Move(_state, ended);
                _reason = notStopped;
            }

            foreach (StepRecord record in _records.Where(IsWaiting))
            {
                record.Move(StepState.Skipped, string.Empty, reason: null);
            }

            string run = _state switch
            {
                StepState.Passed => "Run ended",
                StepState.Stopped => "Run stopped",
                _ => "Run failed",
            };
            _stage = $"{run}; {(notStopped is null ? "the recording stopped" : "the recording did not stop")}";
            Publish();
        }
        finally
        {
            Release();
        }
    }

    /// <summary>
    /// Records the script's request for the application's normal shutdown (<c>application.stop</c>); <see cref="Finish"/>
    /// asks for it once the body has reached its <c>end</c>.
    /// </summary>
    internal void RequestApplicationStop() => _stopRequested = true;

    /// <summary>Marks a moment by name, now on the lookup's clock; a mark of the same name replaces it.</summary>
    /// <param name="name">The mark's name.</param>
    /// <returns>The clock's timestamp for the moment.</returns>
    internal long Mark(string name)
    {
        long now = ServiceLookup.Get<TimeProvider>().GetTimestamp();
        _marks[name] = now;
        return now;
    }

    /// <summary>Reads when a mark was made.</summary>
    /// <param name="name">The mark's name.</param>
    /// <returns>The clock's timestamp for it.</returns>
    /// <exception cref="ScriptStepException">This execution has no mark of that name.</exception>
    internal long Marked(string name) =>
        _marks.TryGetValue(name, out long at) ? at : throw new ScriptStepException($"There is no mark {name} in this run.");

    /// <summary>
    /// Keeps a component's recovery watch for its matching wait, replacing and disposing the one kept before for that
    /// component; every watch kept is disposed when the run finishes.
    /// </summary>
    /// <param name="component">The component's part name.</param>
    /// <param name="watch">The watch.</param>
    internal void Watch(string component, [Owned] RecoveryWatch watch)
    {
        ArgumentNullException.ThrowIfNull(watch);
        RecoveryWatch? earlier = _watches.GetValueOrDefault(component);
        _watches[component] = watch;
        earlier?.Dispose();
    }

    /// <summary>Gets the recovery watch kept for a component.</summary>
    /// <param name="component">The component's part name.</param>
    /// <returns>The watch, or <see langword="null"/> when no crash of it was requested in this run.</returns>
    internal RecoveryWatch? Watched(string component) => _watches.GetValueOrDefault(component);

    /// <summary>
    /// Takes ownership of the execution's browser operations: what releases them (its audio contexts and observers) is
    /// disposed when the run finishes, whether it passed, failed or was stopped. An execution owns them once.
    /// </summary>
    /// <param name="release">What releases them.</param>
    /// <exception cref="InvalidOperationException">The execution already owns them.</exception>
    internal void OwnBrowser([Owned] IDisposable release)
    {
        ArgumentNullException.ThrowIfNull(release);
        _browser = _browser is null ? release : throw new InvalidOperationException("This execution already owns its browser operations.");
    }

    /// <summary>Takes the run as it is now.</summary>
    /// <returns>The snapshot.</returns>
    internal RunSnapshot Snapshot() => new(_state, _stage, _reason, [.. _records.Select(record => record.Snapshot())]);

    private static bool IsWaiting(StepRecord record) => record.State == StepState.Waiting;

    // Stops the recording; returns why it did not stop, or null. A failure here must not hide the run's own outcome.
    private static string? StopRecording()
    {
        try
        {
            ServiceLookup.Get<IRunRecorder>().StopAsync().GetAwaiter().GetResult();
            return null;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return $"The recording did not stop: {error.Message}";
        }
    }

    // Waits until the screen has drawn the step, unless a part is Down: the waiter for Down is in place before the drawing
    // wait starts, so a part already Down skips it and one going Down during it releases it. The unused wait is cancelled
    // and let end on every way out, which removes the waiter; that cancellation is not the run being stopped. With no part
    // Down, a drawing wait that fails fails the step.
    private void Drawn() => DrawnOrDownAsync().GetAwaiter().GetResult();

    private async Task DrawnOrDownAsync()
    {
        using var released = CancellationTokenSource.CreateLinkedTokenSource(Stopping);
        Task down = ServiceLookup.Get<IStatus>().WhenAnyDownAsync(released.Token);
        Task drawn = down.IsCompletedSuccessfully ? Task.CompletedTask : ServiceLookup.Get<IDiagnosticsDisplay>().DrawnAsync(released.Token);
        try
        {
            _ = await Task.WhenAny(drawn, down).ConfigureAwait(false);
        }
        finally
        {
            await released.CancelAsync().ConfigureAwait(false);
            await down.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        if (down.IsCompletedSuccessfully)
        {
            await drawn.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            return;
        }

        await drawn.ConfigureAwait(false);
    }

    // Lets go of what the execution holds: every component's watch, and its browser operations.
    private void Release()
    {
        foreach (RecoveryWatch watch in _watches.Values)
        {
            watch.Dispose();
        }

        _watches.Clear();
        _browser?.Dispose();
        _browser = null;
    }

    // The step's record for this turn: its current one while still Waiting; otherwise (a loop's next turn) a new record,
    // listed after every record that has started or been skipped, so the list reads in the order things happened.
    private StepRecord ThisTurn(StepPlan plan)
    {
        StepRecord record = _current[plan];
        if (IsWaiting(record))
        {
            return record;
        }

        StepRecord next = new(plan, record.Turn + 1);
        _records.Insert(_records.FindLastIndex(done => !IsWaiting(done)) + 1, next);
        _current[plan] = next;
        return next;
    }

    private StepState EndedBy(Exception error) => IsStop(error) ? StepState.Stopped : StepState.Failed;

    private string ReasonFor(Exception error) => IsStop(error) ? "The run was stopped." : error.Message;

    private bool IsStop(Exception error) => error is OperationCanceledException && Stopping.IsCancellationRequested;

    private void Publish() => _changed(Snapshot());
}
