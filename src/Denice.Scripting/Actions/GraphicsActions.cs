// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Scripting.Run;
using Denice.Scripting.Values;

namespace Denice.Scripting.Actions;

/// <summary>
/// The graphics crash actions, so a diagnostics run records what a graphics failure does (Tim: "We'll need a way to do
/// that with the diagnostics run and we can actualy then record what happens."). One action, <c>graphics.crash</c>, with
/// <c>when: now</c> (Chromium's GPU crash, mid-run) or <c>when: at-quit</c> (the copy still on the GPU when CEF shuts
/// down, #189). Nothing crashes unless a script calls it.
/// </summary>
internal static class GraphicsActions
{
    /// <summary>
    /// The longest a mid-run crash may take before its step fails, measured on the lookup's clock: the browser's pump
    /// takes the request within a frame, and Chromium's GPU thread crashes as soon as it reads it.
    /// </summary>
    internal static readonly TimeSpan CrashLimit = TimeSpan.FromSeconds(10);

    private static readonly ActionParameter When =
        ActionParameter.Choice("when", ("now", GraphicsCrashMoment.Now), ("at-quit", GraphicsCrashMoment.AtQuit));

    /// <summary>Lists the actions.</summary>
    /// <returns>The actions.</returns>
    internal static IEnumerable<ScriptAction> Actions() =>
        [ScriptAction.Of<GraphicsCrashMoment>("graphics.crash", When, Crash, WordsFor)];

    private static StepWords WordsFor(GraphicsCrashMoment moment) => moment == GraphicsCrashMoment.Now
        ? new StepWords("Crashing the graphics", "The graphics crashed")
        : new StepWords("Setting the graphics to crash at quit", "The graphics will crash at quit");

    // Asks for the crash. At quit, it returns at once: the crash comes when the run ends. Now, Denice ends with it, so the
    // step can only end by failing, when the graphics have not crashed within the limit.
    private static void Crash(GraphicsCrashMoment moment, CancellationToken stopping)
    {
        ServiceLookup.Get<IGraphicsCrashTrigger>().Request(moment);
        if (moment == GraphicsCrashMoment.AtQuit)
        {
            return;
        }

        Task.Delay(CrashLimit, ServiceLookup.Get<TimeProvider>(), stopping).GetAwaiter().GetResult();
        throw new ScriptStepException($"The graphics did not crash within {CrashLimit.TotalSeconds:0} seconds.");
    }
}
