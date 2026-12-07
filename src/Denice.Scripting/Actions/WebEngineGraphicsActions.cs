// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using System.Threading;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Scripting.Run;

namespace Denice.Scripting.Actions;

/// <summary>
/// The action that forces a crash of the web engine's graphics (GPU) process, so a diagnostics run records what it does
/// (Tim: "We'll need a way to do that with the diagnostics run and we can actualy then record what happens."). Its name is the part's name with <c>.crash</c>: <c>webengine.graphics.crash</c>. It forces the crash.
/// </summary>
internal static class WebEngineGraphicsActions
{
    /// <summary>Lists the actions.</summary>
    /// <returns>The actions.</returns>
    internal static IEnumerable<ScriptAction> Actions() =>
        [ScriptAction.Of($"{IStatus.WebEngineGraphics}.crash", Crash, new StepWords("Forcing a crash of the web engine’s graphics", "The crash was forced"))];

    // Forces the crash, unless the run is stopping.
    private static void Crash(CancellationToken stopping)
    {
        stopping.ThrowIfCancellationRequested();
        ServiceLookup.Get<IGraphicsCrashTrigger>().Request();
    }
}
