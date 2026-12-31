// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;

namespace Denice.Desktop.Startup;

/// <summary>
/// The application page's warm-up lead through the embedded page module (<see cref="PageOperation.LeadPrepare"/>, then <see cref="PageOperation.LeadStart"/>): the page plays
/// Lead-in 50's static and hum, the samples before its cue, through Web Audio on a fresh context of the attempt's execution,
/// so they reach the mixer only by the browser's own audio path; releasing the execution stops them and refuses any later
/// call of it (<see cref="PageModuleCalls.Release"/>).
/// </summary>
internal sealed class PageLeadIn : ILeadInPage
{
    /// <summary>The lead's loss when the page did not prepare it: a fixed description.</summary>
    internal const string NotPrepared = "the page did not prepare the warm-up's lead";

    /// <summary>The lead's loss when the page did not start it: a fixed description.</summary>
    internal const string NotStarted = "the page did not start the warm-up's lead";

    /// <summary>Why a repair failed when the page refused it: a fixed description, never the page's own words.</summary>
    internal const string NotRecovered = "the page did not recover its Web Audio";

    private static readonly Lazy<JsonObject> Samples = new(() => new JsonObject
    {
        ["left"] = Convert.ToBase64String(MemoryMarshal.AsBytes(HostSound.Inviting.LeadLeft)),
        ["right"] = Convert.ToBase64String(MemoryMarshal.AsBytes(HostSound.Inviting.LeadRight)),
    });

    /// <summary>Initializes a new instance of the <see cref="PageLeadIn"/> class. Made only in the assembly's Register method.</summary>
    internal PageLeadIn()
    {
    }

    /// <inheritdoc />
    public void Prepare(Guid execution, Action prepared, Action<string> failed, CancellationToken stop)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        ArgumentNullException.ThrowIfNull(failed);
        var arguments = (JsonObject)Samples.Value.DeepClone();
        Follow(ServiceLookup.Get<PageModuleCalls>().CallAsync(execution, PageOperation.LeadPrepare, arguments, stop), "prepare", prepared, () => failed(NotPrepared));
    }

    /// <inheritdoc />
    public void Start(Guid execution, Action<string> failed, CancellationToken stop)
    {
        ArgumentNullException.ThrowIfNull(failed);
        Follow(ServiceLookup.Get<PageModuleCalls>().CallAsync(execution, PageOperation.LeadStart, [], stop), "start", static () => { }, () => failed(NotStarted));
    }

    /// <inheritdoc />
    public void Recover(Guid execution, Action<int, string> recovered, Action<string> failed, CancellationToken stop)
    {
        ArgumentNullException.ThrowIfNull(recovered);
        ArgumentNullException.ThrowIfNull(failed);
        _ = ServiceLookup.Get<PageModuleCalls>().CallAsync(execution, PageOperation.RecoverWebAudio, [], stop).ContinueWith(
            answered =>
            {
                if (answered.IsCompletedSuccessfully)
                {
                    JsonObject value = answered.Result.Value;
                    recovered(Count(value, "opened") + Count(value, "woke"), Recovered(value));
                }
                else if (answered.IsFaulted)
                {
                    failed(NotRecovered);
                }
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    /// <inheritdoc />
    public void Release(Guid execution) => ServiceLookup.Get<PageModuleCalls>().Release(execution);

    /// <summary>Writes one line of the startup lead's page calls on the run's clock: an outcome or a number, never page text.</summary>
    /// <param name="state">The state.</param>
    internal static void Line(string state) =>
        ServiceLookup.Get<IConsole>().WriteLine(string.Create(CultureInfo.InvariantCulture, $"startup lead page state={state} ms={ServiceLookup.Get<IRunClock>().Milliseconds}"));

    // The page's answer to a repair as its numbers alone.
    private static string Recovered(JsonObject answer) => string.Create(
        CultureInfo.InvariantCulture,
        $"the page checked {Count(answer, "checked")} audio context(s), woke {Count(answer, "woke")} and opened {Count(answer, "opened")} silent one; its output time advanced from {Seconds(answer, "from"):R} s to {Seconds(answer, "contextTime"):R} s at page ms {Seconds(answer, "pageMs"):R}");

    private static int Count(JsonObject answer, string name) => answer[name]?.GetValue<int>() ?? 0;

    private static double Seconds(JsonObject answer, string name) => answer[name]?.GetValue<double>() ?? 0;

    // Follows one call: the run's line names only the outcome, never the page's own words.
    private static void Follow(Task<PageAnswer> call, string step, Action done, Action failed) =>
        _ = call.ContinueWith(
            answered =>
            {
                Line(step + "-" + answered.Status switch
                {
                    TaskStatus.RanToCompletion => "done",
                    TaskStatus.Canceled => "cancelled",
                    _ => "failed",
                });
                if (answered.IsCompletedSuccessfully)
                {
                    done();
                }
                else if (answered.IsFaulted)
                {
                    failed();
                }
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
}
