// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using System.Linq;
using Denice.Scripting.Actions;

namespace Denice.Scripting.Script;

/// <summary>
/// Gate 4 (Rules): <c>run</c> ends with <c>end</c> (<c>Line 5: run must end with end.</c>), so the recording is always
/// told to stop, and nothing follows an <c>end</c> in its list, where it could never run. <c>application.stop</c> is the
/// run's last call, right before that <c>end</c>: never inside another step, and with nothing between it and the end.
/// </summary>
internal static class ScriptRules
{
    /// <summary>Checks a script's rules.</summary>
    /// <param name="script">The script, past gate 3.</param>
    /// <exception cref="ScriptException">A rule does not hold; the message names the line.</exception>
    internal static void Check(ScriptDocument script)
    {
        if (script.Run[^1] is not EndStep)
        {
            throw new ScriptException(ScriptGate.Rules, script.RunLastLine, "run must end with end.");
        }

        NothingAfterEnd(script.Run);
        StopLastBeforeEnd(script.Run);
    }

    // application.stop only as run's own step right before its end.
    private static void StopLastBeforeEnd(IReadOnlyList<ScriptStep> run)
    {
        for (int index = 0; index < run.Count; index++)
        {
            if (IsStop(run[index]) && index != run.Count - 2)
            {
                throw new ScriptException(ScriptGate.Rules, run[index].Line, $"{ApplicationActions.StopName} comes right before run's end, with nothing between them.");
            }

            NoStopInside(run[index].Bodies);
        }
    }

    private static void NoStopInside(IEnumerable<IReadOnlyList<ScriptStep>> bodies)
    {
        foreach (ScriptStep step in bodies.SelectMany(body => body))
        {
            if (IsStop(step))
            {
                throw new ScriptException(ScriptGate.Rules, step.Line, $"{ApplicationActions.StopName} is a step of run itself, right before its end, not inside another step.");
            }

            NoStopInside(step.Bodies);
        }
    }

    private static bool IsStop(ScriptStep step) => step is CallStep { Action: ApplicationActions.StopName };

    private static void NothingAfterEnd(IReadOnlyList<ScriptStep> steps)
    {
        int end = steps.ToList().FindIndex(step => step is EndStep);
        if (end >= 0 && end < steps.Count - 1)
        {
            throw new ScriptException(ScriptGate.Rules, steps[end + 1].Line, "Nothing can follow end in its list; this step would never run.");
        }

        foreach (IReadOnlyList<ScriptStep> body in steps.SelectMany(step => step.Bodies))
        {
            NothingAfterEnd(body);
        }
    }
}
