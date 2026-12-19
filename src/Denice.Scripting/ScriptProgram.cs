// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Threading;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Scripting.Run;

namespace Denice.Scripting;

/// <summary>
/// A script that passed the four gates and was built into its expression tree, ready to run. Read once and built
/// before it runs, so later edits to its file have no effect.
/// </summary>
public sealed class ScriptProgram
{
    private readonly Action<ScriptRun> _body;
    private readonly IReadOnlyList<StepPlan> _plans;

    /// <summary>Initializes a new instance of the <see cref="ScriptProgram"/> class.</summary>
    /// <param name="body">The compiled tree.</param>
    /// <param name="plans">The run's steps.</param>
    internal ScriptProgram(Action<ScriptRun> body, IReadOnlyList<StepPlan> plans)
    {
        _body = body;
        _plans = plans;
    }

    /// <summary>Gets the compiled tree, for the check that it runs interpreted.</summary>
    internal Delegate Compiled => _body;

    /// <summary>Gets the settings the script gives for its run, checked at gate 3; empty when it gives none.</summary>
    internal IReadOnlyDictionary<Setting, string> Settings { get; private init; } = new Dictionary<Setting, string>();

    /// <summary>
    /// Gives the diagnostics-script settings provider the settings the script gives for its run (<see cref="IScriptSettings"/>);
    /// called once the script is loaded and before the window opens, so the first frame reads them. A script with no
    /// <c>settings</c> gives none, and the provider passes through.
    /// </summary>
    public void ApplySettings() => ServiceLookup.Get<IScriptSettings>().Apply(Settings);

    /// <summary>
    /// Runs the script on the calling thread, which is the run's own thread: each action call waits until it is done.
    /// However it ends (passed, failed or stopped) the recording is told to stop, in the run's finally.
    /// </summary>
    /// <param name="changed">Receives a new snapshot after every change, on the run's thread.</param>
    /// <param name="stopping">Stops the run: the running step is Stopped and the steps after it are Skipped.</param>
    /// <returns>The run as it ended.</returns>
    public RunSnapshot Run(Action<RunSnapshot> changed, CancellationToken stopping)
    {
        ArgumentNullException.ThrowIfNull(changed);
        var run = new ScriptRun(_plans, changed, stopping);
        run.Start();
        _body(run);
        return run.Snapshot();
    }

    /// <summary>Gets this script with the settings it gives for its run.</summary>
    /// <param name="settings">The settings, checked at gate 3.</param>
    /// <returns>The script.</returns>
    internal ScriptProgram With(IReadOnlyDictionary<Setting, string> settings) => new(_body, _plans) { Settings = settings };
}
