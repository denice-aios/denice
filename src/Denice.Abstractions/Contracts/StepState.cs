// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>
/// The six states of the one state model every step of a diagnostics run, and the run itself, is in. Tim: "it must
/// have a reportable stage and and be in one of n number of states in a state machine." The moves between them are the
/// run's rules, kept in C# by the script runner; the screen only draws the state it is sent.
/// </summary>
public enum StepState
{
    /// <summary>Not started yet.</summary>
    Waiting,

    /// <summary>Running now; its stage says what it is doing.</summary>
    Running,

    /// <summary>Final: it returned.</summary>
    Passed,

    /// <summary>Final: it threw; its reason says why.</summary>
    Failed,

    /// <summary>Final: the run was stopped while it ran.</summary>
    Stopped,

    /// <summary>Final: never reached, or its branch was not taken.</summary>
    Skipped,
}
