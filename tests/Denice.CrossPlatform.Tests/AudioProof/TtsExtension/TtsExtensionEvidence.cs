// Copyright (c) Denice.ai. All rights reserved.

using System.Text.Json;
using System.Text.Json.Nodes;
using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// Writes the Linux page speech proof's two evidence files, whatever happened to the run: tts-extension.json (every
/// verdict, the reason for each failed one, the evidence and the run's own facts) and tts-relay.json (the bridge's journal
/// and the events it dispatched).
/// </summary>
internal static class TtsExtensionEvidence
{
    /// <summary>The verdict file's name.</summary>
    internal const string VerdictFile = "tts-extension.json";

    /// <summary>The relay file's name.</summary>
    internal const string RelayFile = "tts-relay.json";

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    /// <summary>Evaluates the run and writes both files.</summary>
    /// <param name="services">The system services whose filesystem receives the files.</param>
    /// <param name="directory">The evidence directory; created if missing.</param>
    /// <param name="run">What the run recorded.</param>
    /// <param name="facts">The run's own facts, kept under "run".</param>
    /// <returns>The verdict report that was written.</returns>
    internal static JsonObject Write(ISystemServices services, string directory, TtsExtensionVerdicts.Run run, JsonObject facts)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(run);
        services.FileSystem.GetDirectoryWriter().CreateDirectory(directory);
        var relayed = new JsonObject
        {
            ["journal"] = run.Journal.DeepClone(),
            ["dispatches"] = new JsonArray([.. run.Dispatches.Select(dispatch => Describe(dispatch))]),
        };
        services.FileSystem.GetFileWriter().WriteAllText(Path.Combine(directory, RelayFile), relayed.ToJsonString(Indented));
        JsonObject report = TtsExtensionVerdicts.Evaluate(run);
        report["run"] = facts;
        services.FileSystem.GetFileWriter().WriteAllText(Path.Combine(directory, VerdictFile), report.ToJsonString(Indented));
        return report;
    }

    /// <summary>The run as far as the bridge saw it, for a run that produced no browser evidence (it failed or hung).</summary>
    /// <param name="observer">The bridge's observer.</param>
    /// <param name="engine">The stub engine.</param>
    /// <param name="failure">Why the run ended early.</param>
    /// <param name="realPlaybackConnects">Chromium's unredirected playback connections, or null where not counted.</param>
    /// <param name="texts">The utterance texts.</param>
    /// <param name="connection">What the run observed about the extension's connection so far, or null.</param>
    /// <returns>The run.</returns>
    internal static TtsExtensionVerdicts.Run Incomplete(RecordingSpeechObserver observer, StubSpeechEngine engine, string failure, long? realPlaybackConnects, IReadOnlyList<string> texts, TtsConnectionVerdicts.Connection? connection = null)
    {
        ArgumentNullException.ThrowIfNull(observer);
        ArgumentNullException.ThrowIfNull(engine);
        return new TtsExtensionVerdicts.Run
        {
            Journal = observer.Journal(),
            Page = null,
            Utterances = Spoken(engine),
            Dispatches = observer.Dispatches,
            EngineCancels = engine.Cancels,
            Packets = [],
            PacketTimes = [],
            PageOffsetMilliseconds = 0,
            PageOffsetUncertaintyMilliseconds = 0,
            Voice = StubSpeechEngine.VoiceName,
            Lang = StubSpeechEngine.VoiceLanguage,
            RealPlaybackConnects = realPlaybackConnects,
            Failure = failure,
            Texts = texts,
            Connection = connection,
        };
    }

    /// <summary>Gets the utterances the stub engine spoke, with their extension numbers, in speak order.</summary>
    /// <param name="engine">The stub engine.</param>
    /// <returns>The utterances.</returns>
    internal static IReadOnlyList<TtsExtensionVerdicts.Spoken> Spoken(StubSpeechEngine engine)
    {
        ArgumentNullException.ThrowIfNull(engine);
        IReadOnlyList<StubSpeechPlan> plans = engine.Plans;
        IReadOnlyList<Linux.Browser.SpeechRequest> requests = engine.Requests;
        return [.. plans.Select((plan, index) => new TtsExtensionVerdicts.Spoken(requests[index].Id, plan))];
    }

    private static JsonObject Describe(Linux.Browser.SpeechDispatch dispatch)
    {
        JsonObject json = dispatch.ToJson();
        json["observedHostMs"] = dispatch.Event.Observed;
        json["dispatchedHostMs"] = dispatch.Dispatched;
        return json;
    }
}
