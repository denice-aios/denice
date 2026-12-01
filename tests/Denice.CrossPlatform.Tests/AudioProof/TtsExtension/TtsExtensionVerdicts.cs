// Copyright (c) Denice.ai. All rights reserved.

using System.Text.Json.Nodes;
using Denice.CrossPlatform.Linux.Browser;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The Linux page speech proof's verdicts, for the production speech bridge driven by the stub engine, computed from what
/// the run recorded: the bridge's journal and dispatched events, the page case's result, the stub's plans and the mixer's
/// drained output (read back with <see cref="StubMix"/>). Capability: extensionLoaded, ttsEngineApiPresent, voiceListed,
/// onSpeakReached, pauseResumeDeclarable. Events with sample-timed stub playback: allTrusted, wordEvents, pauseEffective,
/// resumeEffective, cancelDelivered, stubSamplesInMix, noDirectOutput, with eventLatencyMs per page event. With the run's
/// connection evidence, also the connection verdicts of <see cref="TtsConnectionVerdicts"/> and its findings.
/// </summary>
internal static class TtsExtensionVerdicts
{
    /// <summary>The page case's utterance tags, in the order of <see cref="Run.Texts"/>.</summary>
    internal static readonly IReadOnlyList<string> Tags = ["full", "paused", "cancelled"];

    /// <summary>Computes every verdict and the evidence behind it.</summary>
    /// <param name="run">What the run recorded.</param>
    /// <returns>The verdict object; "accept" is true only when every verdict holds.</returns>
    internal static JsonObject Evaluate(Run run)
    {
        ArgumentNullException.ThrowIfNull(run);
        JsonArray voices = run.Page?["voices"] as JsonArray ?? [];
        JsonArray events = run.Page?["events"] as JsonArray ?? [];
        var detail = new JsonObject
        {
            ["voices"] = voices.DeepClone(),
            ["otherVoicesListed"] = new JsonArray([.. voices.Where(voice => !Is(voice?["name"], run.Voice)).Select(voice => voice?.DeepClone())]),
            ["eventsReceived"] = new JsonArray([.. events.Select(item => item?.DeepClone())]),
            ["pageError"] = run.Page?["error"]?.DeepClone(),
            ["runFailure"] = run.Failure,
        };
        JsonObject verdicts = Capability(run, voices, detail);
        verdicts["allTrusted"] = events.Count > 0 && events.All(item => Is(item?["isTrusted"], true));
        var mix = StubMix.Analyze([.. run.Utterances.Select(utterance => utterance.Plan)], run.Packets, run.PacketTimes);
        int[] order = [.. run.Texts.Select(text => run.Utterances.ToList().FindIndex(utterance => string.Equals(utterance.Plan.Text, text, StringComparison.Ordinal)))];
        verdicts["wordEvents"] = WordEvents(run, mix, order, events, detail);
        verdicts["pauseEffective"] = Pause(run, mix, order[1], events, detail, out bool resumed);
        verdicts["resumeEffective"] = resumed;
        verdicts["cancelDelivered"] = Cancel(run, mix, order[2], events, detail);
        verdicts["stubSamplesInMix"] = Samples(run, mix, order, detail);

        // No direct output: the extension's voice is listed and is the only voice (no native speech-dispatcher voice), and
        // Chromium made no unredirected playback connection (null when the pass has no PulseAudio-compatible server).
        verdicts["noDirectOutput"] = voices.Count > 0 && voices.All(voice => Is(voice?["name"], run.Voice)) && run.RealPlaybackConnects is null or 0;
        detail["realPlaybackConnects"] = run.RealPlaybackConnects;
        detail["eventLatencyMs"] = Latencies(run, mix, order, events);
        detail["pageClock"] = new JsonObject { ["hostMinusPageMs"] = run.PageOffsetMilliseconds, ["uncertaintyMs"] = run.PageOffsetUncertaintyMilliseconds };
        JsonObject reasons = Reasons(run, verdicts, detail);
        JsonNode? findings = null;
        if (run.Connection is { } connection)
        {
            // The extension's connection to the application server, its discovery and its reconnection after a restart.
            JsonObject judged = TtsConnectionVerdicts.Evaluate(connection);
            foreach ((string name, JsonNode? value) in judged["verdicts"]!.AsObject().ToArray())
            {
                verdicts[name] = value?.DeepClone();
            }

            foreach ((string name, JsonNode? value) in judged["reasons"]!.AsObject().ToArray())
            {
                reasons[name] = run.Failure is null ? value?.DeepClone() : value + "; " + run.Failure;
            }

            detail["connection"] = judged["evidence"]!.DeepClone();
            findings = judged["findings"]!.DeepClone();
        }

        var report = new JsonObject { ["accept"] = run.Failure is null && verdicts.All(pair => Is(pair.Value, true)), ["verdicts"] = verdicts, ["reasons"] = reasons, ["evidence"] = detail };
        if (findings is not null)
        {
            report["findings"] = findings;
        }

        return report;
    }

    private static JsonObject Capability(Run run, JsonArray voices, JsonObject detail)
    {
        // Whether the extension loaded and whether pause and resume can be declared at all: Chromium's manifest parser
        // refuses them, so the worker declares them with chrome.ttsEngine.updateVoices and reports what getVoices then shows.
        JsonNode? Logged(string kind) => Entries(run.Journal, "log").FirstOrDefault(entry => Is(entry?["body"]?["kind"], kind))?["body"]?["details"];
        JsonNode? loaded = Logged("loaded");
        JsonNode? declared = Logged("declared");
        JsonNode?[] speaks = [.. Entries(run.Journal, "speak")];
        string?[] reported = declared?["reportedEventTypes"] is JsonArray types ? [.. types.Select(type => type?.ToString())] : [];
        detail["workerLoaded"] = loaded?.DeepClone();
        detail["declared"] = declared?.DeepClone();
        detail["onSpeak"] = new JsonArray([.. speaks.Select(entry => entry?.DeepClone())]);
        return new JsonObject
        {
            ["extensionLoaded"] = loaded is not null,
            ["ttsEngineApiPresent"] = loaded is not null && Is(loaded["ttsEngine"], true) && Is(loaded["onSpeak"], true),
            ["voiceListed"] = voices.Any(voice => Is(voice?["name"], run.Voice) && Is(voice?["lang"], run.Lang)),
            ["onSpeakReached"] = speaks.Any(entry => Is(entry?["body"]?["utterance"], run.Texts[0]) && Is(entry?["body"]?["options"]?["voiceName"], run.Voice)),
            ["pauseResumeDeclarable"] = declared is not null && Is(declared["ok"], true) && reported.Contains("pause") && reported.Contains("resume"),
        };
    }

    private static JsonObject Reasons(Run run, JsonObject verdicts, JsonObject detail)
    {
        // One line per failed verdict: the run's own failure or the page's error where there is one, else where to look.
        string? general = run.Failure ?? detail["pageError"]?.ToString();
        var reasons = new JsonObject();
        foreach (KeyValuePair<string, JsonNode?> verdict in verdicts.Where(pair => !Is(pair.Value, true)))
        {
            string specific = verdict.Key switch
            {
                "extensionLoaded" => "no 'loaded' message from the speech extension's service worker reached the bridge (see Chromium's log for an extension load error)",
                "ttsEngineApiPresent" => detail["workerLoaded"] is null ? "the worker never reported" : "chrome.ttsEngine or its onSpeak is missing in the worker",
                "voiceListed" => "speechSynthesis.getVoices() did not list " + run.Voice + " (" + run.Lang + ")",
                "onSpeakReached" => "no onSpeak for the first utterance with the extension's voice reached the bridge",
                "pauseResumeDeclarable" => detail["declared"] is { } declared ? "updateVoices: " + declared.ToJsonString() : "the worker never reported its declared event types",
                _ => "see evidence",
            };
            reasons[verdict.Key] = general is null ? specific : specific + "; " + general;
        }

        return reasons;
    }

    private static IEnumerable<JsonNode?> Entries(JsonArray journal, string path) => journal.Where(entry => Is(entry?["path"], path));

    private static bool Is(JsonNode? node, string expected) => node is JsonValue value && value.TryGetValue(out string? text) && string.Equals(text, expected, StringComparison.Ordinal);

    private static bool Is(JsonNode? node, bool expected) => node is JsonValue value && value.TryGetValue(out bool flag) && flag == expected;

    private static double? Number(JsonNode? node) => node is JsonValue value && value.TryGetValue(out double number) ? number : null;

    private static int? Integer(JsonNode? node) => node is JsonValue value && value.TryGetValue(out int number) ? number : null;

    private static JsonNode?[] Of(JsonArray events, string tag) => [.. events.Where(item => Is(item?["u"], tag))];

    private static SpeechDispatch[] Dispatched(Run run, int utterance, string type) =>
        utterance < 0 ? [] : [.. run.Dispatches.Where(dispatch => dispatch.Utterance == run.Utterances[utterance].Id && string.Equals(dispatch.Event.Type, type, StringComparison.Ordinal))];

    private static bool WordEvents(Run run, StubMix mix, int[] order, JsonArray events, JsonObject detail)
    {
        // Full and paused: one boundary per word, in order, with the word's index and length. Cancelled: at least the
        // words mixed before the stop, never more than were mixed.
        var counts = new JsonObject();
        bool ok = true;
        for (int index = 0; index < Tags.Count; index++)
        {
            StubSpeechPlan? plan = order[index] < 0 ? null : run.Utterances[order[index]].Plan;
            JsonNode?[] words = [.. Of(events, Tags[index]).Where(item => Is(item?["type"], "boundary"))];
            int mixed = plan is null ? 0 : Enumerable.Range(0, plan.Events.Count).Count(at => string.Equals(plan.Events[at].Type, "word", StringComparison.Ordinal) && mix.EventMixedMilliseconds(order[index], at) is not null);
            int expected = index < 2 ? plan?.Words.Count ?? -1 : mixed;
            bool matches = plan is not null && words.Length <= plan.Words.Count
                && words.Select((item, at) => Integer(item?["charIndex"]) == plan.Words[at].CharIndex && Integer(item?["charLength"]) == plan.Words[at].Length && Is(item?["name"], "word")).All(same => same);
            bool counted = index < 2 ? words.Length == expected : words.Length >= 1 && words.Length <= mixed;
            ok &= matches && counted;
            counts[Tags[index]] = new JsonObject { ["expected"] = expected, ["received"] = words.Length, ["wordsMixed"] = mixed, ["matchPlan"] = matches };
        }

        detail["wordEventsReceived"] = counts;
        return ok;
    }

    private static bool Pause(Run run, StubMix mix, int utterance, JsonArray events, JsonObject detail, out bool resumed)
    {
        // Paused: the bridge reports the pause once the mix has gone silent and resume when it releases the hold. No stub
        // sample is in any mixed packet from the pause's time up to resume's (the mixer queues no packet for a cycle with no
        // stream and no speech, so the window may hold none: the recording is silent there), the utterance's tone was mixed
        // both before the pause and after the resume, so the hold really interrupted it, the page saw the pause event and
        // speechSynthesis.paused, and no word boundary arrived while paused. Resumed: the whole utterance was mixed and the
        // page saw resume, then end.
        JsonNode?[] page = Of(events, "paused");
        int pauseAt = Array.FindIndex(page, item => Is(item?["type"], "pause"));
        int resumeAt = Array.FindIndex(page, item => Is(item?["type"], "resume"));
        int endAt = Array.FindIndex(page, item => Is(item?["type"], "end"));
        bool flagged = Is(run.Page?["phases"]?["whilePaused"]?["paused"], true) && Is(run.Page?["phases"]?["whilePaused"]?["speaking"], true);
        SpeechDispatch? hold = Dispatched(run, utterance, "pause").FirstOrDefault();
        SpeechDispatch? release = Dispatched(run, utterance, "resume").FirstOrDefault();
        double heldMs = hold?.Event.Observed ?? 0;
        double releasedMs = release?.Event.Observed ?? double.MaxValue;
        int packets = 0;
        long sounding = 0;
        for (int index = 0; hold is not null && index < run.PacketTimes.Count; index++)
        {
            if (run.PacketTimes[index] >= heldMs && run.PacketTimes[index] < releasedMs)
            {
                packets++;
                sounding += run.Packets[index].Count(sample => sample != 0f);
            }
        }

        double?[] tone = utterance < 0 ? [] : [.. Enumerable.Range(0, run.Utterances[utterance].Plan.Samples.Length).Select(frame => mix.FrameMixedMilliseconds(utterance, frame))];
        int toneBefore = tone.Count(time => time is { } at && at < heldMs);
        int toneAfter = tone.Count(time => time is { } at && at >= releasedMs);
        bool quietWords = pauseAt >= 0 && resumeAt > pauseAt && !page[(pauseAt + 1)..resumeAt].Any(item => Is(item?["type"], "boundary"));
        int framesMixed = utterance < 0 ? 0 : mix.FramesMixed(utterance);
        int planFrames = utterance < 0 ? -1 : run.Utterances[utterance].Plan.Samples.Length;
        resumed = release is not null && framesMixed == planFrames && resumeAt >= 0 && endAt > resumeAt && Is(run.Page?["pausedResult"], "end");
        detail["pause"] = new JsonObject
        {
            ["heldHostMs"] = hold?.Event.Observed,
            ["releasedHostMs"] = release?.Event.Observed,
            ["packetsWhileHeld"] = packets,
            ["stubSamplesWhileHeld"] = sounding,
            ["toneFramesBeforePause"] = toneBefore,
            ["toneFramesAfterResume"] = toneAfter,
            ["pageFlagsWhilePaused"] = run.Page?["phases"]?["whilePaused"]?.DeepClone(),
            ["pagePauseEvent"] = pauseAt >= 0,
            ["pageResumeEvent"] = resumeAt >= 0,
            ["noBoundaryWhilePaused"] = quietWords,
            ["framesMixed"] = framesMixed,
            ["planFrames"] = planFrames,
        };
        return hold is not null && release is not null && releasedMs > heldMs && sounding == 0 && toneBefore > 0 && toneAfter > 0 && flagged && pauseAt >= 0 && quietWords;
    }

    private static bool Cancel(Run run, StubMix mix, int utterance, JsonArray events, JsonObject detail)
    {
        // The page's cancel reached the bridge's stop, which cancelled the engine; the stub's speech stopped before its
        // end, and the page got an error event with error "interrupted" or "canceled" and no end.
        JsonNode?[] page = Of(events, "cancelled");
        JsonNode? error = page.FirstOrDefault(item => Is(item?["type"], "error"));
        bool reason = Is(error?["error"], "interrupted") || Is(error?["error"], "canceled");
        int framesMixed = utterance < 0 ? 0 : mix.FramesMixed(utterance);
        int planFrames = utterance < 0 ? -1 : run.Utterances[utterance].Plan.Samples.Length;
        bool onStop = Entries(run.Journal, "stop").Any();
        bool stopped = utterance >= 0 && onStop && run.EngineCancels >= 1 && framesMixed < planFrames;
        bool noEnd = !page.Any(item => Is(item?["type"], "end")) && Dispatched(run, utterance, "end").Length == 0;
        detail["cancel"] = new JsonObject
        {
            ["pageError"] = error?["error"]?.DeepClone(),
            ["pageResult"] = run.Page?["cancelledResult"]?.DeepClone(),
            ["onStopReached"] = onStop,
            ["engineCancels"] = run.EngineCancels,
            ["framesMixed"] = framesMixed,
            ["planFrames"] = planFrames,
            ["pageFlagsAfterCancel"] = run.Page?["phases"]?["afterCancel"]?.DeepClone(),
        };
        return reason && stopped && noEnd;
    }

    private static bool Samples(Run run, StubMix mix, int[] order, JsonObject detail)
    {
        // Nothing else sounds in the proof's mix, so its non-zero samples must be exactly the stub tone, utterance after
        // utterance in speak order, and the full and paused utterances must be mixed to the end.
        bool complete = order[0] >= 0 && order[1] >= 0
            && mix.FramesMixed(order[0]) == run.Utterances[order[0]].Plan.Samples.Length
            && mix.FramesMixed(order[1]) == run.Utterances[order[1]].Plan.Samples.Length;
        detail["stubSamples"] = new JsonObject
        {
            ["matched"] = mix.Matched,
            ["inMix"] = mix.InMix,
            ["identical"] = mix.Identical,
            ["fullAndPausedComplete"] = complete,
            ["perUtterance"] = new JsonArray([.. run.Utterances.Select((utterance, index) => new JsonObject { ["id"] = utterance.Id, ["text"] = utterance.Plan.Text, ["framesMixed"] = mix.FramesMixed(index), ["planFrames"] = utterance.Plan.Samples.Length, ["toneFrames"] = utterance.Plan.ToneFrames })]),
        };
        return mix.Matched > 0 && mix.Identical && complete;
    }

    private static JsonArray Latencies(Run run, StubMix mix, int[] order, JsonArray events)
    {
        // The k-th page event of a type pairs with the k-th dispatched event of the matching type for the same utterance.
        // Page arrival is mapped to host time with the page clock; each latency carries its uncertainty. A start, word or
        // end is timed from the mix itself (when its sample was mixed); a pause or resume from when the bridge saw it take
        // effect.
        var latencies = new JsonArray();
        for (int index = 0; index < Tags.Count; index++)
        {
            if (order[index] < 0)
            {
                continue;
            }

            Spoken utterance = run.Utterances[order[index]];
            var used = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (JsonNode? item in Of(events, Tags[index]))
            {
                string page = item?["type"]?.GetValue<string>() ?? string.Empty;
                string engine = string.Equals(page, "boundary", StringComparison.Ordinal) ? "word" : page;
                int nth = used.GetValueOrDefault(engine);
                used[engine] = nth + 1;
                SpeechDispatch? dispatch = Dispatched(run, order[index], engine).ElementAtOrDefault(nth);
                int[] same = [.. Enumerable.Range(0, utterance.Plan.Events.Count).Where(at => string.Equals(utterance.Plan.Events[at].Type, engine, StringComparison.Ordinal))];
                int planned = nth < same.Length ? same[nth] : -1;
                double? mixed = planned >= 0 && engine is "start" or "word" or "end" ? mix.EventMixedMilliseconds(order[index], planned) : dispatch?.Event.Observed;
                double? arrival = Number(item?["at"]) + run.PageOffsetMilliseconds;
                latencies.Add(new JsonObject
                {
                    ["u"] = Tags[index],
                    ["type"] = page,
                    ["charIndex"] = item?["charIndex"]?.DeepClone(),
                    ["pageArrivalHostMs"] = arrival,
                    ["mixedHostMs"] = mixed,
                    ["observedHostMs"] = dispatch?.Event.Observed,
                    ["dispatchedHostMs"] = dispatch?.Dispatched,
                    ["latencyMs"] = arrival - mixed,
                    ["observedToPageMs"] = arrival - dispatch?.Event.Observed,
                    ["uncertaintyMs"] = run.PageOffsetUncertaintyMilliseconds,
                });
            }
        }

        return latencies;
    }

    /// <summary>One utterance the stub engine spoke.</summary>
    /// <param name="Id">The extension's utterance number.</param>
    /// <param name="Plan">Its stub speech.</param>
    internal sealed record Spoken(int Id, StubSpeechPlan Plan);

    /// <summary>What one run recorded.</summary>
    internal sealed class Run
    {
        /// <summary>Gets the bridge's journal.</summary>
        internal required JsonArray Journal { get; init; }

        /// <summary>Gets the page case's result, or null if it returned none.</summary>
        internal required JsonNode? Page { get; init; }

        /// <summary>Gets the utterances the stub engine spoke, in speak order.</summary>
        internal required IReadOnlyList<Spoken> Utterances { get; init; }

        /// <summary>Gets the events the bridge dispatched.</summary>
        internal required IReadOnlyList<SpeechDispatch> Dispatches { get; init; }

        /// <summary>Gets the times the bridge cancelled the engine.</summary>
        internal required int EngineCancels { get; init; }

        /// <summary>Gets the mixer's drained left-channel packets.</summary>
        internal required IReadOnlyList<float[]> Packets { get; init; }

        /// <summary>Gets each packet's host time in milliseconds.</summary>
        internal required IReadOnlyList<long> PacketTimes { get; init; }

        /// <summary>Gets host milliseconds minus page milliseconds.</summary>
        internal required double PageOffsetMilliseconds { get; init; }

        /// <summary>Gets the page clock's uncertainty in milliseconds.</summary>
        internal required double PageOffsetUncertaintyMilliseconds { get; init; }

        /// <summary>Gets the stub voice's name.</summary>
        internal required string Voice { get; init; }

        /// <summary>Gets the stub voice's language.</summary>
        internal required string Lang { get; init; }

        /// <summary>Gets Chromium's unredirected playback connections, or null where the pass cannot count them.</summary>
        internal required long? RealPlaybackConnects { get; init; }

        /// <summary>Gets why the run ended early (a timeout, an exception or the watchdog), or null.</summary>
        internal string? Failure { get; init; }

        /// <summary>Gets the texts of the full, paused and cancelled utterances.</summary>
        internal required IReadOnlyList<string> Texts { get; init; }

        /// <summary>Gets what the run observed about the extension's connection to the application server, or null.</summary>
        internal TtsConnectionVerdicts.Connection? Connection { get; init; }
    }
}
