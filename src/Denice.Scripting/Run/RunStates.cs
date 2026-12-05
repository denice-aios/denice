// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using Denice.Abstractions.Contracts;

namespace Denice.Scripting.Run;

/// <summary>
/// The moves of the six-state model, the only copy of these rules in Denice (the Diagnostics page only draws the
/// snapshots it is sent): "Waiting → Running or Skipped; Running → Passed, Failed or Stopped; the last four are final."
/// The run uses the same model as its steps.
/// </summary>
public static class RunStates
{
    private static readonly FrozenDictionary<StepState, StepState[]> Moves = new Dictionary<StepState, StepState[]>
    {
        [StepState.Waiting] = [StepState.Running, StepState.Skipped],
        [StepState.Running] = [StepState.Passed, StepState.Failed, StepState.Stopped],
    }.ToFrozenDictionary();

    /// <summary>Gets a value indicating whether a state can move to another.</summary>
    /// <param name="from">The state now.</param>
    /// <param name="to">The state it would move to.</param>
    /// <returns><see langword="true"/> when the model allows the move.</returns>
    public static bool CanMove(StepState from, StepState to) =>
        Moves.TryGetValue(from, out StepState[]? next) && Array.IndexOf(next, to) >= 0;

    /// <summary>Gets a value indicating whether a state is final: nothing leaves it.</summary>
    /// <param name="state">The state.</param>
    /// <returns><see langword="true"/> for Passed, Failed, Stopped and Skipped.</returns>
    public static bool IsFinal(StepState state) => !Moves.ContainsKey(state);

    /// <summary>Moves a state to another.</summary>
    /// <param name="from">The state now.</param>
    /// <param name="to">The state to move to.</param>
    /// <returns>The new state.</returns>
    /// <exception cref="InvalidOperationException">The model does not allow the move.</exception>
    public static StepState Move(StepState from, StepState to) =>
        CanMove(from, to) ? to : throw new InvalidOperationException($"No move {from} -> {to}.");
}
