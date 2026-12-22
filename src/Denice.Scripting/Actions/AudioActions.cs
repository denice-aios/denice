// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Scripting.Run;
using Denice.Scripting.Values;

namespace Denice.Scripting.Actions;

/// <summary>
/// The browser's sound and marker actions, each one named operation of the current browser's Diagnostics
/// (<see cref="IBrowserDiagnostics"/>) for this execution, which then owns its browser operations until the run finishes
/// (<see cref="BrowserRelease"/>). <c>diagnostics.audio.tone</c> plays a sine (<see cref="ToneSpec"/>);
/// <c>diagnostics.audio.sequence</c> schedules segments on one context's clock (<see cref="AudioSequence"/>), and as it
/// sends them to the browser stores the mark <c>&lt;name&gt;.started</c> exactly as <c>diagnostics.mark</c> does;
/// <c>diagnostics.audio.close</c> closes one of the execution's contexts; <c>diagnostics.sync-marker</c> records a named
/// marker in picture and sound with AvSync's flash and tone. Names and contexts are plain names (letters, digits, <c>-</c>
/// and <c>.</c>), printed as they are. Their typed readers refuse, when the script loads, a field they
/// do not take, one they need and are not given, a repeated segment name, a value of the wrong kind or out of range, a
/// <c>frequencyHz</c> for a ramp and a sine without one, each with its YAML path and line. A step fails when its operation
/// fails or its timeout passes, and stops when the run is stopped.
/// </summary>
internal static class AudioActions
{
    private const string Sine = "sine";

    // What a sequence's mark adds to its name: the mark first-measured.started for the sequence first-measured.
    private const string Started = ".started";

    private static readonly ActionParameter Name = ActionParameter.Plain("name");
    private static readonly ActionParameter Context = ActionParameter.Plain("context");
    private static readonly ActionParameter Frequency = ActionParameter.Hertz("frequencyHz");
    private static readonly ActionParameter Seconds = ActionParameter.Seconds("seconds");
    private static readonly ActionParameter Level = ActionParameter.Level("level");
    private static readonly ActionParameter Timeout = ActionParameter.Seconds("timeout");
    private static readonly ActionParameter Open = ActionParameter.Truth("open");
    private static readonly ActionParameter KeepOpen = ActionParameter.Truth("keepOpen");
    private static readonly ActionParameter Offset = ActionParameter.Offset("offset");

    private static readonly ActionParameter Channel =
        ActionParameter.Choice("channel", ("left", AudioChannel.Left), ("right", AudioChannel.Right), ("both", AudioChannel.Both));

    private static readonly ActionParameter Waveform =
        ActionParameter.Choice("waveform", ("ramp", AudioWaveform.Ramp), (Sine, AudioWaveform.Sine));

    private static readonly ActionParameter Segments = ActionParameter.Read("segments", ReadSegments);

    /// <summary>Lists the actions.</summary>
    /// <returns>The actions.</returns>
    internal static IEnumerable<ScriptAction> Actions() =>
    [
        ScriptAction.Of(
            "diagnostics.audio.tone",
            [Name, Frequency, Seconds, Level, Channel, Timeout],
            values => new ToneSpec((string)values[0]!, (double)values[1]!, (TimeSpan)values[2]!, (double)values[3]!, (AudioChannel)values[4]!, (TimeSpan)values[5]!),
            Tone,
            tone => new StepWords($"Playing the tone {tone.Name}", $"The tone {tone.Name} played")),
        ScriptAction.Of(
            "diagnostics.audio.sequence",
            [Name, Context, Open, KeepOpen, Segments, Timeout],
            values => new AudioSequence((string)values[0]!, (string)values[1]!, (bool)values[2]!, (bool)values[3]!, (IReadOnlyList<AudioSegment>)values[4]!, (TimeSpan)values[5]!),
            Sequence,
            sequence => new StepWords($"Playing the sequence {sequence.Name}", $"The sequence {sequence.Name} played")),
        ScriptAction.Of<string, TimeSpan>("diagnostics.audio.close", Context, Timeout, Close, (context, _) => new StepWords($"Closing the audio context {context}", $"The audio context {context} is closed")),
        ScriptAction.Of<string, TimeSpan>("diagnostics.sync-marker", Name, Timeout, SyncMarker, (name, _) => new StepWords($"Marking {name} in picture and sound", $"{name} is marked in picture and sound")),
    ];

    private static void Tone(ScriptRun run, ToneSpec tone, CancellationToken stopping) =>
        Done(Browser(run).ToneAsync(run.Execution, tone, stopping));

    // The sequence is sent to the browser under the mark <name>.started, stored and written as diagnostics.mark does.
    private static void Sequence(ScriptRun run, AudioSequence sequence, CancellationToken stopping)
    {
        IBrowserDiagnostics browser = Browser(run);
        TimingActions.Mark(run, sequence.Name + Started, stopping);
        Done(browser.SequenceAsync(run.Execution, sequence, stopping));
    }

    private static void Close(ScriptRun run, string context, TimeSpan timeout, CancellationToken stopping) =>
        Done(Browser(run).CloseAudioAsync(run.Execution, context, timeout, stopping));

    private static void SyncMarker(ScriptRun run, string name, TimeSpan timeout, CancellationToken stopping) =>
        Done(Browser(run).SyncMarkerAsync(run.Execution, name, timeout, stopping));

    // The browser's Diagnostics, its operations owned by this execution from its first one until the run finishes.
    private static IBrowserDiagnostics Browser(ScriptRun run)
    {
        if (!run.OwnsBrowser)
        {
            run.OwnBrowser(new BrowserRelease(run.Execution));
        }

        return ServiceLookup.Get<IBrowserDiagnostics>();
    }

    // Waits for the operation: a timeout fails the step with what timed out.
    private static void Done(Task operation)
    {
        try
        {
            operation.GetAwaiter().GetResult();
        }
        catch (TimeoutException late)
        {
            throw new ScriptStepException(late.Message, late);
        }
    }

    // A nonempty list of segments, each a record: name, waveform, offset, seconds, level and channel, and frequencyHz only
    // with waveform: sine; every name once.
    private static IReadOnlyList<AudioSegment> ReadSegments(ArgumentLiteral segments)
    {
        IReadOnlyList<ArgumentLiteral> items = segments.Items();
        if (items.Count == 0)
        {
            throw segments.Refusal("needs at least one segment");
        }

        var read = new List<AudioSegment>(items.Count);
        var names = new List<ArgumentLiteral>(items.Count);
        foreach (ArgumentLiteral item in items)
        {
            ArgumentFields fields = item.Fields([Name.Name, Waveform.Name, Offset.Name, Seconds.Name, Level.Name, Channel.Name], [Frequency.Name]);
            ArgumentLiteral name = fields.Required(Name.Name);
            names.Add(name);
            var waveform = (AudioWaveform)Waveform.ValueOf(fields.Required(Waveform.Name));
            read.Add(new AudioSegment(
                (string)Name.ValueOf(name),
                waveform,
                (TimeSpan)Offset.ValueOf(fields.Required(Offset.Name)),
                (TimeSpan)Seconds.ValueOf(fields.Required(Seconds.Name)),
                (double)Level.ValueOf(fields.Required(Level.Name)),
                (AudioChannel)Channel.ValueOf(fields.Required(Channel.Name)),
                FrequencyOf(item, fields, waveform)));
        }

        ArgumentLiteral.Distinct(names);
        return read;
    }

    // A sine's frequency, needed with it; a ramp has none, and one given is refused.
    private static double? FrequencyOf(ArgumentLiteral item, ArgumentFields fields, AudioWaveform waveform)
    {
        ArgumentLiteral? frequency = fields.Optional(Frequency.Name);
        if (waveform == AudioWaveform.Sine)
        {
            return frequency is null
                ? throw item.Refusal(string.Create(CultureInfo.InvariantCulture, $"needs {Frequency.Key} with {Waveform.Key} {Sine}"))
                : (double)Frequency.ValueOf(frequency);
        }

        return frequency is null ? null : throw frequency.Refusal($"is only for {Waveform.Key} {Sine}");
    }
}
