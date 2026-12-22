// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using System.Text.Json.Nodes;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Desktop.Audio;

namespace Denice.Desktop.Browser;

/// <summary>
/// The current browser's Diagnostics operations (<see cref="IBrowserDiagnostics"/>): the application page's readiness the
/// browser's watch observes (<see cref="ApplicationPageWatch"/>), and the sound and markers the Diagnostics browser module
/// makes in the page (<see cref="PageModule"/>, through <see cref="PageModuleCalls"/>). Each operation's timeout covers all
/// of it; stopping it releases its execution in the page; what the page observed is published as evidence, one run-output
/// line per stage (<c>browser audio ...</c>, <c>sync-marker ...</c>) and the same text to the audio trace
/// (<see cref="IRedirectionProbe"/>) when it observes. Made only in the assembly's Register method.
/// </summary>
internal sealed class BrowserDiagnostics : IBrowserDiagnostics
{
    /// <summary>The pause after each of the synchronization marker's presses, as AvSync's.</summary>
    internal static readonly TimeSpan SyncPause = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Initializes a new instance of the <see cref="BrowserDiagnostics"/> class. Made only in the assembly's Register method.
    /// </summary>
    internal BrowserDiagnostics()
    {
    }

    /// <inheritdoc />
    public Task ToneAsync(Guid execution, ToneSpec tone, CancellationToken stopping)
    {
        ArgumentNullException.ThrowIfNull(tone);
        return BoundedAsync(execution, $"The tone {tone.Name}", tone.Timeout, bound => PlayToneAsync(execution, tone, bound), stopping);
    }

    /// <inheritdoc />
    public Task SequenceAsync(Guid execution, AudioSequence sequence, CancellationToken stopping)
    {
        ArgumentNullException.ThrowIfNull(sequence);
        return BoundedAsync(execution, $"The sequence {sequence.Name}", sequence.Timeout, bound => PlaySequenceAsync(execution, sequence, bound), stopping);
    }

    /// <inheritdoc />
    public Task CloseAudioAsync(Guid execution, string context, TimeSpan timeout, CancellationToken stopping)
    {
        ArgumentNullException.ThrowIfNull(context);
        return BoundedAsync(execution, $"Closing the audio context {context}", timeout, bound => CloseAsync(execution, context, bound), stopping);
    }

    /// <inheritdoc />
    public Task SyncMarkerAsync(Guid execution, string name, TimeSpan timeout, CancellationToken stopping)
    {
        ArgumentNullException.ThrowIfNull(name);
        return BoundedAsync(execution, $"The synchronization marker {name}", timeout, bound => MarkAsync(execution, name, bound), stopping);
    }

    /// <inheritdoc />
    public Task<PageReadiness> WhenPageReadyAsync(long pageRevision, CancellationToken stopping) =>
        ServiceLookup.Get<ApplicationPageWatch>().WhenReadyAsync(pageRevision, stopping);

    /// <inheritdoc />
    public Task ReleaseAsync(Guid execution)
    {
        ServiceLookup.Get<PageModuleCalls>().Release(execution);
        return Task.CompletedTask;
    }

    private static async Task PlayToneAsync(Guid execution, ToneSpec tone, CancellationToken bound)
    {
        PageAnswer played = await ServiceLookup.Get<PageModuleCalls>().CallAsync(execution, PageOperation.Tone, Tone(tone), bound).ConfigureAwait(false);
        Publish($"browser audio tone name={IRunClock.Quoted(tone.Name)} state=ended", played);
    }

    // The scheduling acknowledgement, then every source's end; each stage's evidence is published as it arrives.
    private static async Task PlaySequenceAsync(Guid execution, AudioSequence sequence, CancellationToken bound)
    {
        string named = $"browser audio sequence name={IRunClock.Quoted(sequence.Name)} context={IRunClock.Quoted(sequence.Context)}";
        PageAnswer scheduled = await ServiceLookup.Get<PageModuleCalls>().CallAsync(execution, PageOperation.Schedule, Sequence(sequence), bound).ConfigureAwait(false);
        Publish($"{named} state=scheduled", scheduled);
        PageAnswer ended = await ServiceLookup.Get<PageModuleCalls>().CallAsync(execution, PageOperation.Finish, new JsonObject { ["name"] = sequence.Name }, bound).ConfigureAwait(false);
        Publish($"{named} state=ended", ended);
    }

    private static async Task CloseAsync(Guid execution, string context, CancellationToken bound)
    {
        PageAnswer closed = await ServiceLookup.Get<PageModuleCalls>().CallAsync(execution, PageOperation.Close, new JsonObject { ["context"] = context }, bound).ConfigureAwait(false);
        Publish($"browser audio close context={IRunClock.Quoted(context)} state=closed", closed);
    }

    // AvSync's technique: the layer laid over the page, the press that starts its audio, a second, the press that flashes
    // the page white and starts the tone, and a trailing second. Both presses are on the page the layer was laid on.
    private static async Task MarkAsync(Guid execution, string name, CancellationToken bound)
    {
        TimeProvider clock = ServiceLookup.Get<TimeProvider>();
        string named = $"sync-marker name={IRunClock.Quoted(name)}";
        PageAnswer armed = await ServiceLookup.Get<PageModuleCalls>().CallAsync(execution, PageOperation.Arm, new JsonObject(), bound).ConfigureAwait(false);
        var point = new PagePoint(armed.Value["x"]!.GetValue<int>(), armed.Value["y"]!.GetValue<int>());
        Publish($"{named} state=armed", armed);
        await ServiceLookup.Get<PageModuleCalls>().PressAsync(execution, armed.Page, point, bound).ConfigureAwait(false);
        Line($"{named} state=activation-pressed");
        await Task.Delay(SyncPause, clock, bound).ConfigureAwait(false);
        await ServiceLookup.Get<PageModuleCalls>().PressAsync(execution, armed.Page, point, bound).ConfigureAwait(false);
        Line($"{named} state=flash-pressed");
        await Task.Delay(SyncPause, clock, bound).ConfigureAwait(false);
    }

    // The tone's arguments for the module.
    private static JsonObject Tone(ToneSpec tone) => new()
    {
        ["name"] = tone.Name,
        ["frequencyHz"] = tone.FrequencyHz,
        ["seconds"] = tone.Seconds.TotalSeconds,
        ["level"] = tone.Level,
        ["channel"] = Channel(tone.Channel),
    };

    // The sequence's arguments for the module.
    private static JsonObject Sequence(AudioSequence sequence) => new()
    {
        ["name"] = sequence.Name,
        ["context"] = sequence.Context,
        ["open"] = sequence.Open,
        ["keepOpen"] = sequence.KeepOpen,
        ["segments"] = new JsonArray([.. sequence.Segments.Select(Segment)]),
    };

    private static JsonObject Segment(AudioSegment segment) => new()
    {
        ["name"] = segment.Name,
        ["waveform"] = segment.Waveform == AudioWaveform.Ramp ? "ramp" : "sine",
        ["offset"] = segment.Offset.TotalSeconds,
        ["seconds"] = segment.Seconds.TotalSeconds,
        ["level"] = segment.Level,
        ["channel"] = Channel(segment.Channel),
        ["frequencyHz"] = segment.FrequencyHz,
    };

    private static string Channel(AudioChannel channel) => channel switch
    {
        AudioChannel.Left => "left",
        AudioChannel.Right => "right",
        _ => "both",
    };

    // Runs one operation within its timeout: past it, the operation fails naming what timed out; stopped, the execution's
    // sources stop and its contexts close in the page, and the stop goes on.
    private static async Task BoundedAsync(Guid execution, string what, TimeSpan timeout, Func<CancellationToken, Task> work, CancellationToken stopping)
    {
        using var deadline = new CancellationTokenSource(timeout, ServiceLookup.Get<TimeProvider>());
        using var bound = CancellationTokenSource.CreateLinkedTokenSource(stopping, deadline.Token);
        try
        {
            await work(bound.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
            ServiceLookup.Get<PageModuleCalls>().Release(execution);
            throw new OperationCanceledException($"{what} was stopped.", stopping);
        }
        catch (OperationCanceledException late) when (deadline.IsCancellationRequested)
        {
            throw new TimeoutException(string.Create(CultureInfo.InvariantCulture, $"{what} did not finish within {timeout.TotalSeconds:0.###} seconds."), late);
        }
    }

    // One stage's evidence: what the page answered, on the run's clock and to the audio trace.
    private static void Publish(string stage, PageAnswer answer) => Line($"{stage} evidence={answer.Value.ToJsonString()}");

    private static void Line(string text)
    {
        string line = string.Create(CultureInfo.InvariantCulture, $"{text} ms={ServiceLookup.Get<IRunClock>().Milliseconds}");
        ServiceLookup.Get<IConsole>().WriteLine(line);
        IRedirectionProbe trace = ServiceLookup.Get<IRedirectionProbe>();
        if (trace.IsOn)
        {
            trace.Note(line);
        }
    }
}
