// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Denice.Composition;
using Denice.Scripting.Run;

namespace Denice.Scripting.Actions;

/// <summary>
/// The pause action (Tim: "Plus a pause and poll action, that provides the tread sleep optoins."): <c>pause</c> with
/// <c>seconds</c>, a number greater than zero such as <c>3</c> or <c>0.1</c>, holds the script's thread for that long on
/// the lookup's clock. Stopping the run ends the pause at once. The list of its actions is fixed; the pause is the
/// registered service's (<see cref="IPauseActions"/>), made only in the assembly's Register method, which each step gets
/// from the lookup when it runs, so no compiled script holds the service.
/// </summary>
internal sealed class PauseActions : IPauseActions
{
    private static readonly ActionParameter Seconds = ActionParameter.Seconds("seconds");

    /// <summary>
    /// Initializes a new instance of the <see cref="PauseActions"/> class. Made only in the assembly's Register method.
    /// </summary>
    internal PauseActions()
    {
    }

    /// <inheritdoc />
    public void Pause(TimeSpan time, CancellationToken stopping) =>
        Task.Delay(time, ServiceLookup.Get<TimeProvider>(), stopping).GetAwaiter().GetResult();

    /// <summary>Lists the actions.</summary>
    /// <returns>The actions.</returns>
    internal static IEnumerable<ScriptAction> Actions() =>
        [ScriptAction.Of<TimeSpan>("pause", Seconds, (time, stopping) => ServiceLookup.Get<IPauseActions>().Pause(time, stopping), WordsFor)];

    // The stage lines the Diagnostics runner shows (diagnostics-message.html): "Pausing 3 seconds", "Paused 3 seconds".
    private static StepWords WordsFor(TimeSpan time)
    {
        string seconds = time == TimeSpan.FromSeconds(1)
            ? "1 second"
            : string.Create(CultureInfo.InvariantCulture, $"{time.TotalSeconds:0.###} seconds");
        return new StepWords($"Pausing {seconds}", $"Paused {seconds}");
    }
}
