// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Linq;
using Denice.Abstractions.Contracts;
using Denice.Scripting.Run;
using FluentAssertions;
using Xunit;

namespace Denice.Tests;

/// <summary>
/// The six-state model's moves, Denice's only copy of them: "Waiting → Running or Skipped; Running → Passed, Failed or
/// Stopped; the last four are final."
/// </summary>
public sealed class RunStatesTests
{
    private static readonly (StepState From, StepState To)[] Allowed =
    [
        (StepState.Waiting, StepState.Running),
        (StepState.Waiting, StepState.Skipped),
        (StepState.Running, StepState.Passed),
        (StepState.Running, StepState.Failed),
        (StepState.Running, StepState.Stopped),
    ];

    public static TheoryData<StepState, StepState> AllowedMoves() => Moves(allowed: true);

    public static TheoryData<StepState, StepState> RefusedMoves() => Moves(allowed: false);

    [Theory]
    [MemberData(nameof(AllowedMoves))]
    public void Move_EveryAllowedMove_Succeeds(StepState from, StepState to)
    {
        RunStates.CanMove(from, to).Should().BeTrue();
        RunStates.Move(from, to).Should().Be(to);
    }

    [Theory]
    [MemberData(nameof(RefusedMoves))]
    public void Move_EveryOtherMove_Throws(StepState from, StepState to)
    {
        Action move = () => RunStates.Move(from, to);

        RunStates.CanMove(from, to).Should().BeFalse();
        move.Should().Throw<InvalidOperationException>().WithMessage($"No move {from} -> {to}.");
    }

    [Theory]
    [InlineData(StepState.Passed)]
    [InlineData(StepState.Failed)]
    [InlineData(StepState.Stopped)]
    [InlineData(StepState.Skipped)]
    public void AFinalState_NeverChangesAgain(StepState final)
    {
        RunStates.IsFinal(final).Should().BeTrue();
        Enum.GetValues<StepState>().Where(to => RunStates.CanMove(final, to)).Should().BeEmpty();
    }

    [Theory]
    [InlineData(StepState.Waiting)]
    [InlineData(StepState.Running)]
    public void WaitingAndRunning_AreNotFinal(StepState state)
    {
        RunStates.IsFinal(state).Should().BeFalse();
    }

    private static TheoryData<StepState, StepState> Moves(bool allowed)
    {
        var data = new TheoryData<StepState, StepState>();
        IEnumerable<(StepState From, StepState To)> every =
            from StepState source in Enum.GetValues<StepState>()
            from StepState target in Enum.GetValues<StepState>()
            select (source, target);
        foreach ((StepState source, StepState target) in every.Where(move => Allowed.Contains(move) == allowed))
        {
            data.Add(source, target);
        }

        return data;
    }
}
