// Copyright (c) Denice.ai. All rights reserved.

using System.Text.Json.Serialization;

namespace Denice.Engine.Diagnostics;

/// <summary>
/// A diagnostics run's or step's state, as the screen draws it. The moves between states are the run's rules, kept in
/// C# by the runner; the screen only draws the state it is sent.
/// </summary>
public enum StepState
{
    /// <summary>Not started.</summary>
    [JsonStringEnumMemberName("waiting")]
    Waiting,

    /// <summary>Under way; its stage says what it is doing.</summary>
    [JsonStringEnumMemberName("running")]
    Running,

    /// <summary>Done, and it worked.</summary>
    [JsonStringEnumMemberName("passed")]
    Passed,

    /// <summary>Done, and it went wrong; its reason says why.</summary>
    [JsonStringEnumMemberName("failed")]
    Failed,

    /// <summary>Stopped before it was done.</summary>
    [JsonStringEnumMemberName("stopped")]
    Stopped,

    /// <summary>Never started, because the run ended first.</summary>
    [JsonStringEnumMemberName("skipped")]
    Skipped,
}
