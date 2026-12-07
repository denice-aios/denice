// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Scripting.Run;

namespace Denice.Scripting.Actions;

/// <summary>
/// The action that forces a crash of the web engine's graphics (GPU) process, so a diagnostics run records what it does
/// (Tim: "We'll need a way to do that with the diagnostics run and we can actualy then record what happens."). Its name is the part's name with <c>.crash</c>: <c>webengine.graphics.crash</c>. It forces the crash, and the step
/// ends when the part reports Down through the status door (<see cref="IStatus"/>).
/// </summary>
internal static class WebEngineGraphicsActions
{
    // How often the step reads the part's state while it waits for Down.
    private static readonly TimeSpan ReadStep = TimeSpan.FromSeconds(0.1);

    /// <summary>Lists the actions.</summary>
    /// <returns>The actions.</returns>
    internal static IEnumerable<ScriptAction> Actions() =>
        [ScriptAction.Of($"{IStatus.WebEngineGraphics}.crash", Crash, new StepWords("Forcing a crash of the web engine’s graphics", "The crash was forced"))];

    // Forces the crash, then waits until the part reports Down.
    private static void Crash(CancellationToken stopping)
    {
        ServiceLookup.Get<IGraphicsCrashTrigger>().Request();
        TimeProvider clock = ServiceLookup.Get<TimeProvider>();
        while (ServiceLookup.Get<IStatus>().Read(IStatus.WebEngineGraphics) is not { State: MachineFactState.Known, Value: PartState.Down })
        {
            Task.Delay(ReadStep, clock, stopping).GetAwaiter().GetResult();
        }
    }
}
