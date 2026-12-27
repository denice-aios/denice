// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Scripting.Run;
using Denice.Scripting.Values;

namespace Denice.Scripting.Actions;

/// <summary>
/// Each component's crash and its matching wait, named after the component's part: <c>webengine.graphics.crash</c> forces a
/// crash of the web engine's graphics (Tim: "We'll need a way to do that with the diagnostics run and we can actualy then
/// record what happens."), <c>webserver.application.crash</c> forces a crash of Denice's web-server host, and each
/// <c>.wait</c> waits for that component's recovery. A crash, with no parameters, returns once its request is accepted; the
/// run keeps the watch it armed, replacing (and disposing) the one kept before for that component. A wait takes an explicit
/// <c>timeout</c> greater than zero that covers every check, uses the watch of the crash before it (none when there was no
/// crash), and passes only once the component passes its checks, writing the evidence's moments on the run's clock; at the
/// timeout it fails naming the component, the timeout and the condition still missing, and stopping the run stops it.
/// </summary>
internal static class ComponentActions
{
    private static readonly ActionParameter Timeout = ActionParameter.Seconds("timeout");

    /// <summary>Lists the actions.</summary>
    /// <returns>The actions.</returns>
    internal static IEnumerable<ScriptAction> Actions() =>
    [
        .. Component(IStatus.WebEngineGraphics, "the web engine’s graphics", ServiceLookup.Get<IGraphicsDiagnostics>),
        .. Component(IStatus.WebServerApplication, "the web server", ServiceLookup.Get<IApplicationDiagnostics>),
    ];

    // A component's crash and wait; the component's owner is got from the lookup at each use.
    private static IEnumerable<ScriptAction> Component(string part, string called, Func<IComponentDiagnostics> owner) =>
    [
        ScriptAction.Of($"{part}.crash", (run, stopping) => Crash(run, part, owner(), stopping), new StepWords($"Forcing a crash of {called}", "The crash was forced")),
        ScriptAction.Of<TimeSpan>($"{part}.wait", Timeout, (run, timeout, stopping) => Wait(run, part, owner(), timeout, stopping), timeout => WaitWords(called, timeout)),
    ];

    private static StepWords WaitWords(string called, TimeSpan timeout) =>
        new(string.Create(CultureInfo.InvariantCulture, $"Waiting up to {Seconds(timeout)} for {called} to recover"), $"{char.ToUpperInvariant(called[0])}{called[1..]} recovered");

    private static string Seconds(TimeSpan time) =>
        time == TimeSpan.FromSeconds(1) ? "1 second" : string.Create(CultureInfo.InvariantCulture, $"{time.TotalSeconds:0.###} seconds");

    // Requests the failure, unless the run is stopping, and keeps the watch for the matching wait.
    private static void Crash(ScriptRun run, string part, IComponentDiagnostics owner, CancellationToken stopping)
    {
        stopping.ThrowIfCancellationRequested();
        run.Watch(part, owner.Crash(stopping));
    }

    // Waits for the recovery the run's watch for the component observes, or for the current component without one, and
    // writes its evidence on the run's clock: "<part> recovered revision=R failed=<ms|none> ready=<ms>".
    private static void Wait(ScriptRun run, string part, IComponentDiagnostics owner, TimeSpan timeout, CancellationToken stopping)
    {
        RecoveryEvidence evidence;
        try
        {
            evidence = owner.WaitAsync(run.Watched(part), timeout, stopping).GetAwaiter().GetResult();
        }
        catch (TimeoutException late)
        {
            throw new ScriptStepException($"{part} did not recover within {Seconds(timeout)}; still missing: {late.Message}", late);
        }

        IRunClock clock = ServiceLookup.Get<IRunClock>();
        string failed = evidence.FailedAt is { } at ? clock.MillisecondsAt(at).ToString(CultureInfo.InvariantCulture) : "none";
        ServiceLookup.Get<IConsole>().WriteLine(string.Create(CultureInfo.InvariantCulture, $"{evidence.Part} recovered revision={evidence.PageRevision} failed={failed} ready={clock.MillisecondsAt(evidence.ReadyAt)}"));
    }
}
