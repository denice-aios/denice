// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Scripting.Run;

namespace Denice.Scripting.Actions;

/// <summary>
/// The run's named timing marks. <c>diagnostics.mark</c> with a <c>name</c> marks this moment of the execution on the
/// lookup's clock (a mark of the same name replaces it) and writes <c>marker name="&lt;name&gt;" ms=&lt;run time&gt;</c> on the
/// run's clock (<see cref="IRunClock"/>); it does not reset the clock or claim a sound has reached the recording.
/// <c>diagnostics.wait</c> with <c>since</c>, a mark of this execution, and <c>seconds</c> waits until that long has passed
/// since the mark, at once when it already has; a mark the execution does not have fails the step, and stopping the run
/// ends the wait.
/// </summary>
internal static class TimingActions
{
    private static readonly ActionParameter Name = ActionParameter.Text("name");
    private static readonly ActionParameter Since = ActionParameter.Text("since");
    private static readonly ActionParameter Seconds = ActionParameter.Seconds("seconds");

    /// <summary>Lists the actions.</summary>
    /// <returns>The actions.</returns>
    internal static IEnumerable<ScriptAction> Actions() =>
    [
        ScriptAction.Of<string>("diagnostics.mark", Name, Mark, name => new StepWords($"Marking {name}", $"Marked {name}")),
        ScriptAction.Of<string, TimeSpan>("diagnostics.wait", Since, Seconds, Wait, WaitWords),
    ];

    private static StepWords WaitWords(string since, TimeSpan time)
    {
        string seconds = string.Create(CultureInfo.InvariantCulture, $"{time.TotalSeconds:0.###} {(time == TimeSpan.FromSeconds(1) ? "second" : "seconds")}");
        return new StepWords($"Waiting until {seconds} after {since}", $"{seconds} after {since} passed");
    }

    // Marks the moment and writes it on the run's clock, unless the run is stopping.
    private static void Mark(ScriptRun run, string name, CancellationToken stopping)
    {
        stopping.ThrowIfCancellationRequested();
        long at = run.Mark(name);
        ServiceLookup.Get<IConsole>().WriteLine(string.Create(CultureInfo.InvariantCulture, $"marker name={IRunClock.Quoted(name)} ms={ServiceLookup.Get<IRunClock>().MillisecondsAt(at)}"));
    }

    // Waits out what is left of the time since the mark.
    private static void Wait(ScriptRun run, string since, TimeSpan time, CancellationToken stopping)
    {
        TimeSpan left = time - ServiceLookup.Get<TimeProvider>().GetElapsedTime(run.Marked(since));
        stopping.ThrowIfCancellationRequested();
        if (left > TimeSpan.Zero)
        {
            Task.Delay(left, ServiceLookup.Get<TimeProvider>(), stopping).GetAwaiter().GetResult();
        }
    }
}
