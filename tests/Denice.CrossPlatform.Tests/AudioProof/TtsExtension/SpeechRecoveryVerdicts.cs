// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using System.Text.Json.Nodes;
using Denice.CrossPlatform.Linux.Browser;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The verdicts of the Linux page speech recovery fixture (DesktopGpuTests): an utterance is sounding when the supervisor's
/// current application server attempt is stopped underneath it, the supervisor starts a new attempt on a new port, the
/// desktop's page follower navigates the browser there and the speech extension reconnects. Seven verdicts, each judged
/// from what the run recorded (the page's speech events, the bridge's journal and dispatches, the stub engine's plans, the
/// drained mix with every cycle's host time, the browser's main-frame navigations and the DevTools commands sent):
/// interruptedUtteranceGotError, noStuckUtterance, followerNavigated, reconnected, subsequentSpeechCorrect,
/// noDuplicatePlayback and mixerContinued. Pure, so its tests run on every leg.
/// </summary>
internal static class SpeechRecoveryVerdicts
{
    /// <summary>The page's tag of the utterance sounding when the outage is induced.</summary>
    internal const string Interrupted = "interrupted";

    /// <summary>The page's tag of the utterance spoken during the outage, right after the interrupted one's error.</summary>
    internal const string OutageProbe = "outage-probe";

    /// <summary>The page's tag of the utterance spoken after recovery.</summary>
    internal const string After = "after";

    /// <summary>The page's tag of the entry each defined page logs before it speaks.</summary>
    internal const string Page = "page";

    /// <summary>How long after its error the interrupted utterance may still show speaking or pending.</summary>
    internal const double SettleMilliseconds = 2000;

    /// <summary>How long after the attempt has stopped a stub sample of the interrupted utterance may still be mixed.</summary>
    internal const double LateMarginMilliseconds = 20;

    /// <summary>The longest gap between consecutive mixer cycles allowed during the outage.</summary>
    internal const double LongestCycleGapMilliseconds = 100;

    /// <summary>The mixer's cycle period in milliseconds (FakeMixerOutput).</summary>
    internal const double CycleMilliseconds = 5;

    /// <summary>The verdict names, in report order.</summary>
    internal static readonly IReadOnlyList<string> Names = ["interruptedUtteranceGotError", "noStuckUtterance", "followerNavigated", "reconnected", "subsequentSpeechCorrect", "noDuplicatePlayback", "mixerContinued"];

    /// <summary>Computes the verdicts.</summary>
    /// <param name="run">What the run recorded.</param>
    /// <returns>An object with "accept", "verdicts", "reasons" and "evidence".</returns>
    internal static JsonObject Evaluate(Run run)
    {
        ArgumentNullException.ThrowIfNull(run);
        var evidence = new JsonObject();
        var reasons = new JsonObject();
        var verdicts = new JsonObject
        {
            ["interruptedUtteranceGotError"] = InterruptedGotError(run, evidence, reasons),
            ["noStuckUtterance"] = NoStuck(run, evidence, reasons),
            ["followerNavigated"] = FollowerNavigated(run, evidence, reasons),
            ["reconnected"] = Reconnected(run, evidence, reasons),
            ["subsequentSpeechCorrect"] = SubsequentCorrect(run, evidence, reasons),
            ["noDuplicatePlayback"] = NoDuplicate(run, evidence, reasons),
            ["mixerContinued"] = MixerContinued(run, evidence, reasons),
        };
        if (run.Failure is { } failure)
        {
            reasons["run"] = failure;
        }

        bool accept = run.Failure is null && verdicts.All(pair => Is(pair.Value, true));
        return new JsonObject { ["accept"] = accept, ["verdicts"] = verdicts, ["reasons"] = reasons, ["evidence"] = evidence };
    }

    /// <summary>Reads the page's speech log entries out of its DevTools Runtime.consoleAPICalled events.</summary>
    /// <param name="events">The page target's protocol events.</param>
    /// <returns>The entries, in order.</returns>
    internal static List<JsonNode> ReadPageLog(IReadOnlyList<JsonNode> events)
    {
        ArgumentNullException.ThrowIfNull(events);
        var entries = new List<JsonNode>();
        foreach (JsonNode item in events)
        {
            if (!Is(item["method"], "Runtime.consoleAPICalled") || item["params"]?["args"] is not JsonArray { Count: > 0 } args
                || args[0]?["value"] is not JsonValue value || !value.TryGetValue(out string? text) || !text.StartsWith(SpeechRecoveryScript.LogPrefix, StringComparison.Ordinal))
            {
                continue;
            }

            if (JsonNode.Parse(text[SpeechRecoveryScript.LogPrefix.Length..]) is { } entry)
            {
                entries.Add(entry);
            }
        }

        return entries;
    }

    /// <summary>Reads the browser's main-frame navigations out of the page target's DevTools Page.frameNavigated events.</summary>
    /// <param name="events">The page target's protocol events.</param>
    /// <returns>The URLs, in order.</returns>
    internal static List<string> MainFrameNavigations(IReadOnlyList<JsonNode> events)
    {
        ArgumentNullException.ThrowIfNull(events);
        return [.. events
            .Where(item => Is(item["method"], "Page.frameNavigated") && item["params"]?["frame"] is JsonObject frame && frame["parentId"] is null)
            .Select(item => item["params"]!["frame"]!["url"]?.GetValue<string>() ?? string.Empty)];
    }

    private static bool InterruptedGotError(Run run, JsonObject evidence, JsonObject reasons)
    {
        JsonNode[] events = Of(run, Interrupted);
        JsonNode? error = events.FirstOrDefault(item => Is(item["type"], "error"));
        int? id = RequestId(run, 0);
        double? induced = run.InducedMs;
        int CountBefore(string type) => id is { } utterance && induced is { } at ? run.Dispatches.Count(item => item.Utterance == utterance && string.Equals(item.Event.Type, type, StringComparison.Ordinal) && item.Dispatched <= at) : 0;
        bool startedBefore = CountBefore("start") > 0;
        bool endedBefore = CountBefore("end") > 0;
        int wordsBefore = CountBefore("word");
        bool ok = error is not null && Is(error["isTrusted"], true) && Is(error["origin"], Origin(run.FirstAddress)) && !events.Any(item => Is(item["type"], "end")) && startedBefore && !endedBefore;
        evidence["interruptedUtterance"] = new JsonObject
        {
            ["text"] = run.InterruptedText,
            ["extensionId"] = id,
            ["soundingWhenInduced"] = startedBefore && !endedBefore,
            ["wordsDispatchedBeforeInduced"] = wordsBefore,
            ["errorCode"] = error?["error"]?.DeepClone(),
            ["errorTrusted"] = error?["isTrusted"]?.DeepClone(),
            ["errorOnPage"] = error?["origin"]?.DeepClone(),
            ["pageEvents"] = new JsonArray([.. events.Select(item => item.DeepClone())]),
        };
        if (error is null)
        {
            reasons["interruptedUtteranceGotError"] = "the page received no error event for the utterance sounding when the attempt stopped";
        }
        else if (!(startedBefore && !endedBefore))
        {
            reasons["interruptedUtteranceGotError"] = "the utterance was not sounding (started and not ended) when the outage was induced";
        }
        else if (!ok)
        {
            reasons["interruptedUtteranceGotError"] = "the error was not a trusted event on the first application page, or the utterance also ended";
        }

        return ok;
    }

    private static bool NoStuck(Run run, JsonObject evidence, JsonObject reasons)
    {
        JsonNode? error = Of(run, Interrupted).FirstOrDefault(item => Is(item["type"], "error"));
        JsonNode? settled = Of(run, Interrupted).FirstOrDefault(item => Is(item["type"], "settled"));
        string? second = Origin(run.SecondAddress);
        JsonNode? recovered = Of(run, Page).FirstOrDefault(item => Is(item["type"], "defined") && Is(item["origin"], second));
        bool settledInTime = settled is not null && Is(settled["speaking"], false) && Is(settled["pending"], false) && Number(settled["waitedMs"]) <= SettleMilliseconds;
        bool recoveredIdle = recovered is not null && Is(recovered["speaking"], false) && Is(recovered["pending"], false);
        JsonNode[] probe = Of(run, OutageProbe);
        string? probeEnd = probe.Select(item => item["type"]?.GetValue<string>()).FirstOrDefault(type => type is "end" or "error");
        bool nextAccepted = Of(run, After).Any(item => Is(item["type"], "start"));
        bool idle = settled is not null ? settledInTime : error is not null && recoveredIdle;
        bool ok = idle && nextAccepted;
        string? observedOn = null;
        if (settled is not null)
        {
            observedOn = "the first application page, after the error";
        }
        else if (recovered is not null)
        {
            observedOn = "the recovered application page, before its first speak (the follower left the first page first)";
        }

        evidence["afterTheError"] = new JsonObject
        {
            ["observedOn"] = observedOn,
            ["settled"] = settled?.DeepClone(),
            ["recoveredPageBeforeSpeaking"] = recovered?.DeepClone(),
            ["boundMs"] = SettleMilliseconds,
            ["outageProbeTerminalEvent"] = probeEnd,
            ["outageProbeEvents"] = new JsonArray([.. probe.Select(item => item.DeepClone())]),
            ["nextSpeakStarted"] = nextAccepted,
        };
        if (!ok)
        {
            reasons["noStuckUtterance"] = !idle
                ? "speechSynthesis still showed speaking or pending after the interrupted utterance's error (or no state was observed)"
                : "the next speak() after recovery did not start";
        }

        return ok;
    }

    private static bool FollowerNavigated(Run run, JsonObject evidence, JsonObject reasons)
    {
        string? first = Origin(run.FirstAddress);
        string? second = Origin(run.SecondAddress);
        List<string> navigations = [.. run.Navigations];
        int firstAt = navigations.FindIndex(url => string.Equals(Origin(url), first, StringComparison.Ordinal));
        int secondAt = navigations.FindIndex(url => string.Equals(Origin(url), second, StringComparison.Ordinal));
        bool startupBetween = firstAt >= 0 && secondAt > firstAt && navigations.Skip(firstAt + 1).Take(secondAt - firstAt - 1).Any(url => url.StartsWith("data:", StringComparison.Ordinal));
        bool devToolsNavigated = run.DevToolsCommands.Any(method => method is "Page.navigate" or "Page.reload" or "Page.navigateToHistoryEntry");
        bool moved = first is not null && second is not null && run.FirstAddress!.Port != run.SecondAddress!.Port;
        bool ok = moved && firstAt >= 0 && secondAt > firstAt && string.Equals(Origin(run.FinalPageUrl), second, StringComparison.Ordinal) && !devToolsNavigated;
        evidence["navigation"] = new JsonObject
        {
            ["oldAddress"] = run.FirstAddress?.ToString(),
            ["newAddress"] = run.SecondAddress?.ToString(),
            ["finalPage"] = run.FinalPageUrl,
            ["mainFrameNavigations"] = new JsonArray([.. navigations.Select(url => JsonValue.Create(url.Length > 120 ? url[..120] + "…" : url))]),
            ["startupPageShownBetween"] = startupBetween,
            ["devToolsCommands"] = new JsonArray([.. run.DevToolsCommands.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Select(method => JsonValue.Create(method))]),
            ["devToolsNavigated"] = devToolsNavigated,
        };
        if (devToolsNavigated)
        {
            reasons["followerNavigated"] = "a DevTools command navigated the page";
        }
        else if (!moved)
        {
            reasons["followerNavigated"] = "the supervisor did not publish a new attempt on a new port";
        }
        else if (!ok)
        {
            reasons["followerNavigated"] = "the browser's main frame did not move from the old attempt's page to the new one's";
        }

        return ok;
    }

    private static bool Reconnected(Run run, JsonObject evidence, JsonObject reasons)
    {
        string? second = Origin(run.SecondAddress);
        JsonObject[] connects = [.. run.Journal.Where(entry => Is(entry?["path"], "log") && Is(entry?["body"]?["kind"], "connected")).Select(entry => (JsonObject)entry!["body"]!["details"]!.DeepClone())];
        bool reported = second is not null && connects.Any(details => Is(details["origin"], second));
        JsonArray handshakes = TtsConnectionVerdicts.Handshakes(run.WorkerEvents);
        string? socket = run.SecondAddress is { } address ? "ws://" + address.Authority + "/platform/" + SpeechBridge.EndpointName : null;
        JsonNode? onNewPort = socket is null ? null : handshakes.FirstOrDefault(item => item?["url"]?.GetValue<string>() is { } url && url.StartsWith(socket, StringComparison.Ordinal) && Integer(item!["status"]) == 101);
        bool pinned = onNewPort is not null && Is(onNewPort["origin"], run.ExpectedOrigin);
        bool observed = run.WorkerEvents is not null;
        bool ok = reported && (!observed || pinned);
        evidence["reconnection"] = new JsonObject
        {
            ["connects"] = new JsonArray([.. connects]),
            ["expectedOrigin"] = run.ExpectedOrigin,
            ["handshakeOnNewPort"] = onNewPort?.DeepClone(),
            ["handshakes"] = handshakes,
            ["workerTarget"] = run.WorkerTarget,
            ["originFrom"] = observed ? "the worker's WebSocket handshake (DevTools)" : "inferred: the server accepts only the pinned origin, and the worker's connection on the new port was accepted",
        };
        if (!ok)
        {
            reasons["reconnected"] = !reported ? "no 'connected' report from the worker for the new attempt's origin" : "no accepted handshake on the new port with the pinned extension Origin";
        }

        return ok;
    }

    private static bool SubsequentCorrect(Run run, JsonObject evidence, JsonObject reasons)
    {
        int index = PlanIndex(run, run.SubsequentText);
        StubSpeechPlan? plan = index < 0 ? null : run.Plans[index];
        JsonNode[] events = Of(run, After);
        JsonNode[] starts = [.. events.Where(item => Is(item["type"], "start"))];
        JsonNode[] words = [.. events.Where(item => Is(item["type"], "boundary"))];
        JsonNode[] ends = [.. events.Where(item => Is(item["type"], "end"))];
        bool trusted = events.Length > 0 && events.All(item => Is(item["isTrusted"], true));
        bool wordsMatch = plan is not null && words.Length == plan.Words.Count
            && words.Select((item, at) => Integer(item["charIndex"]) == plan.Words[at].CharIndex && Integer(item["charLength"]) == plan.Words[at].Length && Is(item["name"], "word")).All(same => same);
        bool onSecond = events.Length > 0 && events.All(item => Is(item["origin"], Origin(run.SecondAddress)));
        Segment? segment = index < 0 ? null : SegmentOf(run, index);
        bool samples = plan is not null && segment is { Mix.Identical: true } && segment.Mix.Matched == plan.ToneFrames;
        bool ok = plan is not null && starts.Length == 1 && Integer(starts[0]["charIndex"]) == 0 && ends.Length == 1 && !events.Any(item => Is(item["type"], "error"))
            && trusted && wordsMatch && onSecond && samples;
        evidence["subsequentUtterance"] = new JsonObject
        {
            ["text"] = run.SubsequentText,
            ["planWords"] = plan is null ? null : new JsonArray([.. plan.Words.Select(word => new JsonObject { ["charIndex"] = word.CharIndex, ["length"] = word.Length })]),
            ["pageEvents"] = new JsonArray([.. events.Select(item => item.DeepClone())]),
            ["allTrusted"] = trusted,
            ["wordsMatchPlan"] = wordsMatch,
            ["toneFrames"] = plan?.ToneFrames,
            ["toneFramesMixed"] = segment?.Mix.Matched,
            ["mixIdentical"] = segment?.Mix.Identical,
        };
        if (plan is null)
        {
            reasons["subsequentSpeechCorrect"] = "the engine never received the utterance spoken after recovery";
        }
        else if (!samples)
        {
            reasons["subsequentSpeechCorrect"] = "its stub samples were not all in the mix, exactly once and in order";
        }
        else if (!ok)
        {
            reasons["subsequentSpeechCorrect"] = "its page events were not one trusted start, one trusted boundary per word with the plan's charIndex and charLength, and one end";
        }

        return ok;
    }

    private static bool NoDuplicate(Run run, JsonObject evidence, JsonObject reasons)
    {
        var segments = new JsonArray();
        bool identical = true;
        for (int index = 0; index < run.Plans.Count; index++)
        {
            Segment segment = SegmentOf(run, index);
            identical &= segment.Mix.Identical;
            segments.Add(new JsonObject
            {
                ["text"] = run.Plans[index].Text,
                ["fromHostMs"] = segment.From,
                ["toHostMs"] = double.IsPositiveInfinity(segment.To) ? null : segment.To,
                ["toneFrames"] = run.Plans[index].ToneFrames,
                ["toneFramesMixed"] = segment.Mix.Matched,
                ["nonZeroInSegment"] = segment.Mix.InMix,
                ["identical"] = segment.Mix.Identical,
                ["firstMismatch"] = segment.Mix.FirstMismatch is { } mismatch
                    ? new JsonObject
                    {
                        ["frame"] = mismatch.Frame,
                        ["mixedIndex"] = mismatch.MixedIndex,
                        ["expected"] = mismatch.Expected,
                        ["actual"] = mismatch.Actual,
                        ["hostMs"] = mismatch.HostMilliseconds,
                    }
                    : null,
            });
        }

        double firstSpeak = run.Plans.Count == 0 ? double.PositiveInfinity : SpeakMs(run, 0) ?? double.PositiveInfinity;

        // Before the first speak the mix is silent from the boot show's end: the show's own sound plays before it.
        int before = NonZero(run, run.BootShowOverMs ?? double.NegativeInfinity, firstSpeak);
        int interrupted = PlanIndex(run, run.InterruptedText);
        Segment? cut = interrupted < 0 ? null : SegmentOf(run, interrupted);
        int late = cut is null || run.StoppedMs is not { } stopped ? -1 : NonZero(run, stopped + LateMarginMilliseconds, cut.To);
        int remaining = cut is null ? -1 : run.Plans[interrupted].ToneFrames - cut.Mix.Matched;
        bool ok = run.Plans.Count > 0 && run.Plans.Count == SpeakCount(run) && identical && before == 0 && cut is not null && remaining > 0 && late == 0;
        evidence["mix"] = new JsonObject
        {
            ["segments"] = segments,
            ["nonZeroBeforeFirstSpeak"] = before,
            ["bootShowOverHostMs"] = run.BootShowOverMs,
            ["interruptedToneFramesNotMixed"] = remaining,
            ["interruptedNonZeroAfterStop"] = late,
            ["lateMarginMs"] = LateMarginMilliseconds,
            ["speaksReceived"] = SpeakCount(run),
            ["plans"] = run.Plans.Count,
        };
        if (!ok)
        {
            reasons["noDuplicatePlayback"] = DuplicateReason(identical && before == 0, remaining, late);
        }

        return ok;
    }

    private static bool MixerContinued(Run run, JsonObject evidence, JsonObject reasons)
    {
        double from = run.InducedMs ?? double.NaN;
        double to = run.SecondReadyMs ?? double.NaN;
        long[] times = [.. run.PacketTimes.Where(time => time >= from && time <= to)];
        double longest = 0;
        for (int index = 1; index < times.Length; index++)
        {
            longest = Math.Max(longest, times[index] - times[index - 1]);
        }

        double window = to - from;
        bool after = run.PacketTimes.Count > 0 && run.PacketTimes[^1] > to;
        bool ok = window > 0 && times.Length >= 0.8 * window / CycleMilliseconds && longest <= LongestCycleGapMilliseconds && after && run.MixerFailure is null;
        evidence["mixer"] = new JsonObject
        {
            ["outageWindowMs"] = double.IsNaN(window) ? null : window,
            ["cyclesInWindow"] = times.Length,
            ["expectedCycles"] = double.IsNaN(window) ? null : Math.Round(window / CycleMilliseconds),
            ["longestGapMs"] = longest,
            ["cyclesAfterRecovery"] = after,
            ["totalCycles"] = run.PacketTimes.Count,
            ["failure"] = run.MixerFailure,
        };
        if (double.IsNaN(window) || window <= 0)
        {
            reasons["mixerContinued"] = "the outage window was not recorded";
        }
        else if (run.MixerFailure is { } failure)
        {
            reasons["mixerContinued"] = "the mixer failed: " + failure;
        }
        else if (!ok)
        {
            reasons["mixerContinued"] = string.Create(CultureInfo.InvariantCulture, $"the mixer output paused during the outage: {times.Length} cycles in {window:F0} ms, longest gap {longest:F0} ms");
        }

        return ok;
    }

    private static string DuplicateReason(bool inSegments, int remaining, int late)
    {
        if (!inSegments)
        {
            return "a stub sample was mixed outside its own utterance's segment, out of order or twice";
        }

        if (remaining <= 0)
        {
            return "the interrupted utterance was mixed in full, so it was not interrupted";
        }

        return late != 0 ? "the interrupted utterance kept sounding after its attempt stopped" : "the engine's utterances do not match the speak requests the bridge received";
    }

    private static Segment SegmentOf(Run run, int index)
    {
        double from = SpeakMs(run, index) ?? double.PositiveInfinity;
        double to = index + 1 < run.Plans.Count ? SpeakMs(run, index + 1) ?? double.PositiveInfinity : double.PositiveInfinity;
        var packets = new List<float[]>();
        var times = new List<long>();
        for (int at = 0; at < run.Packets.Count; at++)
        {
            if (run.RenderedTimes[at] >= from && run.RenderedTimes[at] < to)
            {
                packets.Add(run.Packets[at]);
                times.Add(run.PacketTimes[at]);
            }
        }

        return new Segment(from, to, StubMix.Analyze([run.Plans[index]], packets, times));
    }

    private static int NonZero(Run run, double from, double to)
    {
        int count = 0;
        for (int at = 0; at < run.Packets.Count; at++)
        {
            if (run.RenderedTimes[at] >= from && run.RenderedTimes[at] < to)
            {
                count += run.Packets[at].Count(sample => sample != 0f);
            }
        }

        return count;
    }

    private static int? RequestId(Run run, int index) => index < run.RequestIds.Count ? run.RequestIds[index] : null;

    private static int PlanIndex(Run run, string text)
    {
        for (int index = run.Plans.Count - 1; index >= 0; index--)
        {
            if (string.Equals(run.Plans[index].Text, text, StringComparison.Ordinal))
            {
                return index;
            }
        }

        return -1;
    }

    private static double? SpeakMs(Run run, int index) =>
        RequestId(run, index) is { } id ? run.Journal.Where(entry => Is(entry?["path"], "speak") && Integer(entry?["body"]?["id"]) == id).Select(entry => Number(entry?["hostMs"])).FirstOrDefault() : null;

    private static int SpeakCount(Run run) => run.Journal.Count(entry => Is(entry?["path"], "speak"));

    private static JsonNode[] Of(Run run, string tag) => [.. run.PageLog.Where(item => Is(item["u"], tag))];

    private static string? Origin(Uri? address) => address?.GetLeftPart(UriPartial.Authority);

    private static string? Origin(string? url) => url is not null && Uri.TryCreate(url, UriKind.Absolute, out Uri? address) && address.Scheme is "http" or "https" ? Origin(address) : null;

    private static bool Is(JsonNode? node, string? expected) => node is JsonValue value && value.TryGetValue(out string? text) && string.Equals(text, expected, StringComparison.Ordinal);

    private static bool Is(JsonNode? node, bool expected) => node is JsonValue value && value.TryGetValue(out bool flag) && flag == expected;

    private static double? Number(JsonNode? node) => node is JsonValue value && value.TryGetValue(out double number) ? number : null;

    private static int? Integer(JsonNode? node) => node is JsonValue value && value.TryGetValue(out int number) ? number : null;

    /// <summary>One utterance's share of the mix: the cycles from its speak request to the next one's.</summary>
    private sealed record Segment(double From, double To, StubMix Mix);

    /// <summary>What the recovery run recorded.</summary>
    internal sealed class Run
    {
        /// <summary>Gets the stub engine's plans, in speak order.</summary>
        internal required IReadOnlyList<StubSpeechPlan> Plans { get; init; }

        /// <summary>Gets the extension's utterance id of each plan, in the same order.</summary>
        internal required IReadOnlyList<int> RequestIds { get; init; }

        /// <summary>Gets the bridge's journal (operation, host arrival milliseconds, body).</summary>
        internal required JsonArray Journal { get; init; }

        /// <summary>Gets the events the bridge pushed.</summary>
        internal required IReadOnlyList<SpeechDispatch> Dispatches { get; init; }

        /// <summary>Gets every mixer cycle's left channel (empty for a silent cycle).</summary>
        internal required IReadOnlyList<float[]> Packets { get; init; }

        /// <summary>Gets every mixer cycle's host time in milliseconds.</summary>
        internal required IReadOnlyList<long> PacketTimes { get; init; }

        /// <summary>
        /// Gets the host milliseconds at which every mixer cycle's render finished. A request's samples can only be in cycles
        /// rendered after it arrived, so cycles are assigned to requests by this time, not by their slot.
        /// </summary>
        internal required IReadOnlyList<double> RenderedTimes { get; init; }

        /// <summary>Gets the page's speech log entries (<see cref="ReadPageLog"/>).</summary>
        internal required IReadOnlyList<JsonNode> PageLog { get; init; }

        /// <summary>Gets the browser's main-frame navigations, in order.</summary>
        internal required IReadOnlyList<string> Navigations { get; init; }

        /// <summary>Gets the DevTools methods the fixture sent.</summary>
        internal required IReadOnlyList<string> DevToolsCommands { get; init; }

        /// <summary>Gets the first attempt's address, or null.</summary>
        internal required Uri? FirstAddress { get; init; }

        /// <summary>Gets the new attempt's address, or null.</summary>
        internal required Uri? SecondAddress { get; init; }

        /// <summary>Gets the page's URL at the end, or null.</summary>
        internal required string? FinalPageUrl { get; init; }

        /// <summary>
        /// Gets the host milliseconds at which the boot show was over, its sound played out, before the first speak; null
        /// counts the whole mix before the first speak.
        /// </summary>
        internal double? BootShowOverMs { get; init; }

        /// <summary>Gets the host milliseconds just before the attempt was stopped, or null.</summary>
        internal required double? InducedMs { get; init; }

        /// <summary>Gets the host milliseconds once the attempt had stopped, or null.</summary>
        internal required double? StoppedMs { get; init; }

        /// <summary>Gets the host milliseconds at which the new attempt was ready, or null.</summary>
        internal required double? SecondReadyMs { get; init; }

        /// <summary>Gets the worker's DevTools events, or null when its target was not attached.</summary>
        internal required IReadOnlyList<JsonNode>? WorkerEvents { get; init; }

        /// <summary>Gets how the worker target was found, or why not.</summary>
        internal required string WorkerTarget { get; init; }

        /// <summary>Gets the Origin the speech endpoint allows.</summary>
        internal required string ExpectedOrigin { get; init; }

        /// <summary>Gets the interrupted utterance's text.</summary>
        internal required string InterruptedText { get; init; }

        /// <summary>Gets the text spoken after recovery.</summary>
        internal required string SubsequentText { get; init; }

        /// <summary>Gets the mixer's failure, or null.</summary>
        internal required string? MixerFailure { get; init; }

        /// <summary>Gets why the run ended early, or null.</summary>
        internal required string? Failure { get; init; }
    }
}
