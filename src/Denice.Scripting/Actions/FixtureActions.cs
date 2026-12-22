// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Denice.Composition;
using Denice.Scripting.Run;
using Denice.Scripting.Values;

namespace Denice.Scripting.Actions;

/// <summary>
/// <c>fixture.wait</c>, the native test fixtures' own action, never in the production list (<see cref="ActionCatalogue.Create"/>
/// refuses it): a fixture adds it to the normal list (<see cref="ActionCatalogue.With"/>) and builds its engine over that
/// list. <c>name</c> picks one of the tasks the fixture made, by the name it gave it (any other name is refused when the
/// script loads); <c>timeout</c> is a duration greater than zero. The step passes when the task completes, fails with its
/// failure, fails when the timeout passes first, and stops when the run is stopped. It is a wait on the fixture's own
/// observation, not a callback, a registration or a runner.
/// </summary>
internal sealed class FixtureActions
{
    /// <summary>The action's name.</summary>
    internal const string WaitName = "fixture.wait";

    private static readonly ActionParameter Timeout = ActionParameter.Seconds("timeout");

    private readonly IReadOnlyDictionary<string, Task> _tasks;

    private FixtureActions(IReadOnlyDictionary<string, Task> tasks) => _tasks = tasks;

    /// <summary>Makes the action over a fixture's tasks.</summary>
    /// <param name="tasks">Each task the fixture made, by its name.</param>
    /// <returns>The action.</returns>
    internal static ScriptAction Wait(IReadOnlyDictionary<string, Task> tasks)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        if (tasks.Count == 0)
        {
            throw new ArgumentException("A fixture's wait needs at least one task.", nameof(tasks));
        }

        var fixture = new FixtureActions(tasks.ToDictionary(StringComparer.Ordinal));
        ActionParameter name = ActionParameter.Choice("name", [.. fixture._tasks.Keys.Select(key => (key, key))]);
        return ScriptAction.Of<string, TimeSpan>(WaitName, name, Timeout, fixture.WaitFor, (task, _) => new StepWords($"Waiting for {task}", $"{task} is done"));
    }

    // Waits for the named task within the timeout: Passed when it completes; its failure, the timeout or a stop otherwise.
    private void WaitFor(string name, TimeSpan timeout, CancellationToken stopping)
    {
        try
        {
            _tasks[name].WaitAsync(timeout, ServiceLookup.Get<TimeProvider>(), stopping).GetAwaiter().GetResult();
        }
        catch (TimeoutException late)
        {
            throw new ScriptStepException(string.Create(CultureInfo.InvariantCulture, $"{name} did not complete within {timeout.TotalSeconds:0.###} seconds."), late);
        }
    }
}
