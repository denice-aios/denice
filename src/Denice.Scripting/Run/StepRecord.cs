// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.Scripting.Run;

/// <summary>One step of one run on one turn: its state moves through the six-state model, never back.</summary>
internal sealed class StepRecord
{
    /// <summary>Initializes a new instance of the <see cref="StepRecord"/> class, Waiting.</summary>
    /// <param name="plan">The step.</param>
    /// <param name="turn">The turn: 1, or one more than the step's last record.</param>
    internal StepRecord(StepPlan plan, int turn)
    {
        Plan = plan;
        Turn = turn;
    }

    /// <summary>Gets the step.</summary>
    internal StepPlan Plan { get; }

    /// <summary>Gets the turn.</summary>
    internal int Turn { get; }

    /// <summary>Gets the state.</summary>
    internal StepState State { get; private set; } = StepState.Waiting;

    private string Stage { get; set; } = string.Empty;

    private string? Reason { get; set; }

    /// <summary>Moves to a state, with its stage line and reason.</summary>
    /// <param name="to">The state.</param>
    /// <param name="stage">The stage line.</param>
    /// <param name="reason">Why it Failed or Stopped, or <see langword="null"/>.</param>
    internal void Move(StepState to, string stage, string? reason)
    {
        State = RunStates.Move(State, to);
        Stage = stage;
        Reason = reason;
    }

    /// <summary>Takes the record as it is now.</summary>
    /// <returns>The snapshot.</returns>
    internal StepSnapshot Snapshot() => new(Plan.Line, Plan.Command, Turn, State, Stage, Reason);
}
