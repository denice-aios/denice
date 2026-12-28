// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Threading;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Scripting.Run;

namespace Denice.Scripting;

/// <summary>
/// A script that passed the four gates and was built into its expression tree, ready to run, with the settings its
/// optional <c>settings</c> mapping gives. Read once and built before it runs, so later edits to its file have no effect.
/// </summary>
public sealed class ScriptProgram
{
    private readonly Action<ScriptRun> _body;
    private readonly IReadOnlyList<StepPlan> _plans;

    /// <summary>Initializes a new instance of the <see cref="ScriptProgram"/> class.</summary>
    /// <param name="body">The compiled tree.</param>
    /// <param name="plans">The run's steps.</param>
    /// <param name="settings">The settings the script gives, in order.</param>
    internal ScriptProgram(Action<ScriptRun> body, IReadOnlyList<StepPlan> plans, IReadOnlyList<ScriptSetting> settings)
    {
        _body = body;
        _plans = plans;
        Settings = settings;
    }

    /// <summary>Gets the settings the script's <c>settings</c> mapping gives, in order; empty when it has none.</summary>
    public IReadOnlyList<ScriptSetting> Settings { get; }

    /// <summary>Gets the compiled tree, for the check that it runs interpreted.</summary>
    internal Delegate Compiled => _body;

    /// <summary>
    /// Runs the script on the calling thread, which is the run's own thread: each action call waits until it is done.
    /// However it ends (passed, failed or stopped) the recording is told to stop, in the run's finally. Each run is a new
    /// execution, with its own identifier, marks, watches and shutdown request, so the same built script runs again fresh.
    /// </summary>
    /// <param name="changed">Receives a new snapshot after every change, on the run's thread.</param>
    /// <param name="stopping">Stops the run: the running step is Stopped and the steps after it are Skipped.</param>
    /// <returns>The run as it ended.</returns>
    public RunSnapshot Run(Action<RunSnapshot> changed, CancellationToken stopping) =>
        Run(changed, ServiceLookup.Get<IRandomGenerator>().NewGuid(), stopping);

    /// <summary>
    /// Runs the script as an execution whose identifier its caller made earlier: a native test fixture that prepared browser
    /// audio for that execution during boot, before the script started, connects its preparation to the script this way.
    /// It registers no execution state and changes nothing about production startup; the public <see cref="Run(Action{RunSnapshot}, CancellationToken)"/>
    /// always makes a fresh identifier.
    /// </summary>
    /// <param name="changed">Receives a new snapshot after every change, on the run's thread.</param>
    /// <param name="execution">The execution's identifier.</param>
    /// <param name="stopping">Stops the run: the running step is Stopped and the steps after it are Skipped.</param>
    /// <returns>The run as it ended.</returns>
    internal RunSnapshot Run(Action<RunSnapshot> changed, Guid execution, CancellationToken stopping)
    {
        ArgumentNullException.ThrowIfNull(changed);
        var run = new ScriptRun(_plans, changed, execution, stopping);
        run.Start();
        _body(run);
        return run.Snapshot();
    }
}
