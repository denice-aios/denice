// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Scripting.Values;

namespace Denice.Scripting.Run;

/// <summary>
/// One run of a built script, as its tree reports it: every step's records and the run's own state, moved only by the
/// six-state model, and a new snapshot to the observer after every change. The tree calls these members on the run's
/// own thread (so they are public on this internal type, for the tree to reach): each step is <see cref="Begin"/> then
/// its construct, wrapped so <see cref="Fail"/> runs if either throws, then <see cref="Leave"/>; the whole run in
/// <see cref="Fault"/> if a step failed or was stopped, and always <see cref="Finish"/>, which stops the recording.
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
    private StepState _state = StepState.Waiting;
    private string _stage = NotStarted;
    private string? _reason;
    private bool _ending;

    /// <summary>Initializes a new instance of the <see cref="ScriptRun"/> class: every step Waiting.</summary>
    /// <param name="plans">The script's steps.</param>
    /// <param name="changed">Receives a snapshot after every change, on the run's thread.</param>
    /// <param name="stopping">Stops the run.</param>
    internal ScriptRun(IReadOnlyList<StepPlan> plans, Action<RunSnapshot> changed, CancellationToken stopping)
    {
        _records = [.. StepPlan.InScriptOrder(plans).Select(plan => new StepRecord(plan, 1))];
        _current = _records.ToDictionary(record => record.Plan);
        _changed = changed;
        Stopping = stopping;
    }

    /// <summary>Gets the token that stops the run; an action's wait ends when it is cancelled.</summary>
    public CancellationToken Stopping { get; }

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
    /// page become not responsibe until AFTER we have advanced to the crash."). A step that already ran (a loop's next
    /// turn) starts as a new record, listed after every record that has started or been skipped, so the list reads in
    /// the order things happened.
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
        ServiceLookup.Get<IDiagnosticsDisplay>().DrawnAsync(Stopping).GetAwaiter().GetResult();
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
    /// Finishes the run, always: stops the recording, then the steps still running Pass (or Fail when the recording did
    /// not stop), every step never reached is Skipped, and the run's stage says how it ended.
    /// </summary>
    public void Finish()
    {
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
