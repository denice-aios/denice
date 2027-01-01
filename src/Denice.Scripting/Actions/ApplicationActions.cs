// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using System.Threading;
using Denice.Scripting.Run;

namespace Denice.Scripting.Actions;

/// <summary>
/// The application's actions. <c>application.stop</c>, with no parameters, ends the scenario successfully and asks for the
/// application's normal shutdown, recorded or not ("Diagnostics must provide an explicit action that requests normal
/// application shutdown whether or not recording is active. Normal shutdown finalizes any active recording."). It only
/// records the request on its run: it is the run's last step before its <c>end</c> (<see cref="Script.ScriptRules"/>),
/// and once the body has reached the end, the run's finish asks for the shutdown (<see cref="ScriptRun.Finish"/>).
/// </summary>
internal static class ApplicationActions
{
    /// <summary>The name of the action that asks for the application's normal shutdown.</summary>
    internal const string StopName = "application.stop";

    /// <summary>Lists the actions.</summary>
    /// <returns>The actions.</returns>
    internal static IEnumerable<ScriptAction> Actions() =>
        [ScriptAction.Of(StopName, Stop, new StepWords("Asking Denice to close", "Denice will close"))];

    // Records the shutdown request on the run, unless the run is stopping.
    private static void Stop(ScriptRun run, CancellationToken stopping)
    {
        stopping.ThrowIfCancellationRequested();
        run.RequestApplicationStop();
    }
}
