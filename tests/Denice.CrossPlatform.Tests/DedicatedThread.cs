// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// Runs a blocking test step on its own thread, not a thread-pool thread: a step that blocks until the test releases it
/// (a mix call held inside a fake, or a removal waiting for that call) must not take a pool thread, because the
/// injected clock's timers complete on the pool and a starved pool would stall the very wait the test is observing.
/// </summary>
internal static class DedicatedThread
{
    /// <summary>Starts the step on a new dedicated thread.</summary>
    /// <param name="step">The blocking step.</param>
    /// <returns>A task that completes, or faults, when the step returns.</returns>
    internal static Task Run(Action step) =>
        Task.Factory.StartNew(step, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
}
