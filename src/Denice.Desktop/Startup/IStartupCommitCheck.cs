// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Startup;

/// <summary>
/// A start step whose result can be lost without a callback reaching its evidence in time, such as a status part read on
/// the main loop's passes: the coordinator has it read the result again inside each boundary's decision, so a loss already
/// reported is on the state word before the commit compares it.
/// </summary>
internal interface IStartupCommitCheck
{
    /// <summary>
    /// Render or frame thread: reads the result and, if it is lost, reports the loss through the step's current evidence.
    /// Allocation-free and lock-free.
    /// </summary>
    void CheckBeforeCommit();
}
