// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;

namespace Denice.Desktop.Startup;

/// <summary>
/// The status steps' shared watch (<see cref="StatusStep"/>): the start's owner reads every status part through it on each
/// pass of the main loop, until each step is proven once for the start. A part's health after its proof is its status's,
/// degraded and recovered as any running part's: the watch never takes a proof back.
/// </summary>
internal static class StatusWatch
{
    /// <summary>Main thread: lets each step not yet proven read its part.</summary>
    /// <param name="steps">The registered status steps.</param>
    internal static void Observe(IReadOnlyList<StatusStep> steps)
    {
        foreach (StatusStep step in steps)
        {
            step.Observe();
        }
    }
}
