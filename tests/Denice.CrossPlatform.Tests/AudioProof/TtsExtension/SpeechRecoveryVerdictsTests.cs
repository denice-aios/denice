// Copyright (c) Denice.ai. All rights reserved.

using System.Text.Json.Nodes;
using Denice.CrossPlatform.Linux.Browser;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The Linux page speech recovery fixture's verdicts on every leg, over a synthetic run shaped as the GPU fixture records
/// one: a consistent recovery is accepted, and each failure the fixture exists to catch fails its own verdict.
/// </summary>
public sealed class SpeechRecoveryVerdictsTests
{
    private const string InterruptedText = "one two three four";
    private const string SubsequentText = "after recovery speech";
    private const long MixStartMs = 900;
    private const long MixEndMs = 7500;
    private const double InterruptedSpeakMs = 1000;
    private const double SubsequentSpeakMs = 5000;
    private static readonly Uri First = new("http://127.0.0.1:41001/");
    private static readonly Uri Second = new("http://127.0.0.1:41002/");

    [Fact]
    public void AConsistentRecoveryIsAccepted()
    {
        JsonObject report = SpeechRecoveryVerdicts.Evaluate(Make(new Parts()));
        Assert.True((bool)report["accept"]!, report.ToJsonString());
        Assert.Equal(SpeechRecoveryVerdicts.Names, report["verdicts"]!.AsObject().Select(pair => pair.Key));
        Assert.Equal("synthesis-failed", (string?)report["evidence"]!["interruptedUtterance"]!["errorCode"]);
        Assert.Equal(StubSpeechPlan.Create(InterruptedText).ToneFrames - (2 * StubSpeechPlan.WordFrames), (int)report["evidence"]!["mix"]!["interruptedToneFramesNotMixed"]!);
        Assert.False((bool)report["evidence"]!["navigation"]!["devToolsNavigated"]!);
        Assert.True((bool)report["evidence"]!["navigation"]!["startupPageShownBetween"]!);
    }

    [Fact]
    public void TheInterruptedUtterancesRemainderMixedAfterRecoveryFailsNoDuplicatePlayback()
    {
        StubSpeechPlan interrupted = StubSpeechPlan.Create(InterruptedText);
        JsonObject report = SpeechRecoveryVerdicts.Evaluate(Make(new Parts { Extra = new Placed(5900, interrupted.Samples[24000..]) }));
        Assert.False((bool)report["verdicts"]!["noDuplicatePlayback"]!);
        Assert.False((bool)report["accept"]!);
    }

    [Fact]
    public void SoundBeforeTheBootShowIsOverIsNotCountedBeforeTheFirstSpeak_ButSoundAfterItIs()
    {
        var bootSound = new Placed(910, [.. Enumerable.Repeat(0.25f, 960)]);
        JsonObject over = SpeechRecoveryVerdicts.Evaluate(Make(new Parts { Extra = bootSound, BootShowOverMs = 950 }));
        Assert.True((bool)over["accept"]!, over.ToJsonString());
        Assert.Equal(0, (int)over["evidence"]!["mix"]!["nonZeroBeforeFirstSpeak"]!);

        JsonObject early = SpeechRecoveryVerdicts.Evaluate(Make(new Parts { Extra = bootSound, BootShowOverMs = 905 }));
        Assert.False((bool)early["verdicts"]!["noDuplicatePlayback"]!);
        Assert.Equal(960, (int)early["evidence"]!["mix"]!["nonZeroBeforeFirstSpeak"]!);
    }

    [Fact]
    public void ACycleWhoseSlotIsBeforeTheSpeakButRenderedAfterItBelongsToThatSpeak_ButNotOneRenderedBeforeIt()
    {
        // CI run 47609870338: a cycle stamped 0.245 ms before the speak arrived, rendered after it, carried its first samples.
        var late = new Parts { SubsequentFirstSampleMs = SubsequentSpeakMs - 5, RenderLatencyMs = 5.5 };
        JsonObject accepted = SpeechRecoveryVerdicts.Evaluate(Make(late));
        Assert.True((bool)accepted["accept"]!, accepted.ToJsonString());

        JsonObject early = SpeechRecoveryVerdicts.Evaluate(Make(new Parts { SubsequentFirstSampleMs = SubsequentSpeakMs - 5, RenderLatencyMs = 4.5 }));
        Assert.False((bool)early["verdicts"]!["noDuplicatePlayback"]!);
        Assert.False((bool)early["verdicts"]!["subsequentSpeechCorrect"]!);
    }

    [Fact]
    public void TheSubsequentUtteranceMixedTwiceFailsNoDuplicatePlaybackAndSubsequentSpeech()
    {
        JsonObject report = SpeechRecoveryVerdicts.Evaluate(Make(new Parts { Extra = new Placed(6000, StubSpeechPlan.Create(SubsequentText).Samples) }));
        Assert.False((bool)report["verdicts"]!["noDuplicatePlayback"]!);
        Assert.False((bool)report["verdicts"]!["subsequentSpeechCorrect"]!);
    }

    [Fact]
    public void TheInterruptedUtteranceSoundingAfterItsAttemptStoppedFailsNoDuplicatePlayback()
    {
        JsonObject report = SpeechRecoveryVerdicts.Evaluate(Make(new Parts { StoppedMs = 1450 }));
        Assert.False((bool)report["verdicts"]!["noDuplicatePlayback"]!);
        Assert.Equal("the interrupted utterance kept sounding after its attempt stopped", (string?)report["reasons"]!["noDuplicatePlayback"]);
    }

    [Fact]
    public void NoErrorEventForTheInterruptedUtteranceFailsItsVerdict()
    {
        JsonObject report = SpeechRecoveryVerdicts.Evaluate(Make(new Parts { DropPage = entry => Is(entry, "interrupted", "error") }));
        Assert.False((bool)report["verdicts"]!["interruptedUtteranceGotError"]!);
    }

    [Fact]
    public void SpeakingStillShownAfterTheErrorFailsNoStuckUtterance()
    {
        JsonObject report = SpeechRecoveryVerdicts.Evaluate(Make(new Parts { StuckAfterError = true }));
        Assert.False((bool)report["verdicts"]!["noStuckUtterance"]!);
    }

    [Fact]
    public void ADevToolsNavigationFailsFollowerNavigated()
    {
        JsonObject report = SpeechRecoveryVerdicts.Evaluate(Make(new Parts { Commands = ["Runtime.enable", "Page.navigate"] }));
        Assert.False((bool)report["verdicts"]!["followerNavigated"]!);
        Assert.Equal("a DevTools command navigated the page", (string?)report["reasons"]!["followerNavigated"]);
    }

    [Fact]
    public void AReconnectionWithoutThePinnedOriginFailsReconnected()
    {
        JsonObject report = SpeechRecoveryVerdicts.Evaluate(Make(new Parts { HandshakeOrigin = "http://127.0.0.1:41002" }));
        Assert.False((bool)report["verdicts"]!["reconnected"]!);
    }

    [Fact]
    public void AMixerPauseDuringTheOutageFailsMixerContinued()
    {
        JsonObject report = SpeechRecoveryVerdicts.Evaluate(Make(new Parts { CycleGap = new Gap(2000, 2300) }));
        Assert.False((bool)report["verdicts"]!["mixerContinued"]!);
    }

    [Fact]
    public void ThePageLogAndMainFrameNavigationsAreReadFromDevToolsEvents()
    {
        JsonNode[] events =
        [
            new JsonObject { ["method"] = "Runtime.consoleAPICalled", ["params"] = new JsonObject { ["args"] = new JsonArray(new JsonObject { ["value"] = SpeechRecoveryScript.LogPrefix + "{\"u\":\"after\",\"type\":\"start\"}" }) } },
            new JsonObject { ["method"] = "Runtime.consoleAPICalled", ["params"] = new JsonObject { ["args"] = new JsonArray(new JsonObject { ["value"] = "unrelated" }) } },
            new JsonObject { ["method"] = "Page.frameNavigated", ["params"] = new JsonObject { ["frame"] = new JsonObject { ["url"] = Second.ToString() } } },
            new JsonObject { ["method"] = "Page.frameNavigated", ["params"] = new JsonObject { ["frame"] = new JsonObject { ["url"] = "about:blank", ["parentId"] = "main" } } },
        ];
        JsonNode entry = Assert.Single(SpeechRecoveryVerdicts.ReadPageLog(events));
        Assert.Equal("start", (string?)entry["type"]);
        Assert.Equal([Second.ToString()], SpeechRecoveryVerdicts.MainFrameNavigations(events));
    }

    private static bool Is(JsonNode entry, string tag, string type) => string.Equals((string?)entry["u"], tag, StringComparison.Ordinal) && string.Equals((string?)entry["type"], type, StringComparison.Ordinal);

    private static SpeechRecoveryVerdicts.Run Make(Parts parts)
    {
        StubSpeechPlan interrupted = StubSpeechPlan.Create(InterruptedText);
        StubSpeechPlan subsequent = StubSpeechPlan.Create(SubsequentText);
        string first = First.GetLeftPart(UriPartial.Authority);
        string second = Second.GetLeftPart(UriPartial.Authority);
        MixedCycles mix = Mix(parts, interrupted, subsequent);
        JsonArray journal =
        [
            Logged(500, "connected", first),
            new JsonObject { ["path"] = "speak", ["hostMs"] = InterruptedSpeakMs, ["body"] = new JsonObject { ["op"] = "speak", ["id"] = 1 } },
            Logged(4000, "connected", second),
            new JsonObject { ["path"] = "speak", ["hostMs"] = SubsequentSpeakMs, ["body"] = new JsonObject { ["op"] = "speak", ["id"] = 3 } },
        ];
        SpeechDispatch[] dispatches =
        [
            new(1, 1, new SpeechEvent("start", 0, null, null, 1010), 1010),
            new(2, 1, new SpeechEvent("word", 0, 3, null, 1010), 1010),
            new(3, 1, new SpeechEvent("word", 4, 3, null, 1310), 1310),
            new(4, 3, new SpeechEvent("start", 0, null, null, 5010), 5010),
        ];
        return new SpeechRecoveryVerdicts.Run
        {
            Plans = [interrupted, subsequent],
            RequestIds = [1, 3],
            Journal = journal,
            Dispatches = dispatches,
            Packets = mix.Packets,
            PacketTimes = mix.Times,
            RenderedTimes = mix.RenderedTimes,
            PageLog = [.. PageLog(parts, subsequent).Where(entry => parts.DropPage is null || !parts.DropPage(entry))],
            Navigations = [First.ToString(), "data:text/html,DENICE%20server%20stopped", Second.ToString()],
            DevToolsCommands = parts.Commands,
            FirstAddress = First,
            SecondAddress = Second,
            FinalPageUrl = Second.ToString(),
            BootShowOverMs = parts.BootShowOverMs,
            InducedMs = 1515,
            StoppedMs = parts.StoppedMs,
            SecondReadyMs = 2600,
            WorkerEvents = Worker(parts),
            WorkerTarget = "attached",
            ExpectedOrigin = SpeechExtension.Origin,
            InterruptedText = InterruptedText,
            SubsequentText = SubsequentText,
            MixerFailure = null,
            Failure = null,
        };
    }

    /// <summary>The mix: cycles every 5 ms; the interrupted utterance's first two words from its speak, the next one in full from its own.</summary>
    private static MixedCycles Mix(Parts parts, StubSpeechPlan interrupted, StubSpeechPlan subsequent)
    {
        int frames = (int)((MixEndMs - MixStartMs) * 48);
        float[] timeline = new float[frames];
        void Place(double ms, float[] samples) => samples.CopyTo(timeline, (int)((ms - MixStartMs) * 48));
        Place(InterruptedSpeakMs + 10, interrupted.Samples[..24000]);
        Place(parts.SubsequentFirstSampleMs, subsequent.Samples);
        if (parts.Extra is { } extra)
        {
            Place(extra.Ms, extra.Samples);
        }

        var packets = new List<float[]>();
        var times = new List<long>();
        var rendered = new List<double>();
        for (int start = 0; start < frames; start += FakeMixerOutput.CycleFrames)
        {
            long time = MixStartMs + (start / 48);
            if (parts.CycleGap is { } gap && time > gap.From && time < gap.To)
            {
                continue;
            }

            float[] cycle = timeline[start..Math.Min(frames, start + FakeMixerOutput.CycleFrames)];
            packets.Add(cycle.Any(sample => sample != 0f) ? cycle : []);
            times.Add(time);
            rendered.Add(time + parts.RenderLatencyMs);
        }

        return new MixedCycles(packets, times, rendered);
    }

    private static List<JsonNode> PageLog(Parts parts, StubSpeechPlan subsequent)
    {
        string first = First.GetLeftPart(UriPartial.Authority);
        string second = Second.GetLeftPart(UriPartial.Authority);
        var page = new List<JsonNode>
        {
            Entry(first, "interrupted", "start", 0),
            Entry(first, "interrupted", "boundary", 0, 3),
            Entry(first, "interrupted", "boundary", 4, 3),
            Entry(first, "interrupted", "error", 4, error: "synthesis-failed"),
            new JsonObject { ["u"] = "interrupted", ["type"] = "settled", ["origin"] = first, ["speaking"] = parts.StuckAfterError, ["pending"] = false, ["waitedMs"] = parts.StuckAfterError ? 2000.5 : 3.0 },
            new JsonObject { ["u"] = "outage-probe", ["type"] = "error", ["origin"] = first, ["isTrusted"] = true, ["error"] = "synthesis-failed" },
            new JsonObject { ["u"] = "page", ["type"] = "defined", ["origin"] = second, ["speaking"] = false, ["pending"] = false },
            Entry(second, "after", "start", 0),
        };
        page.AddRange(subsequent.Words.Select(word => Entry(second, "after", "boundary", word.CharIndex, word.Length)));
        page.Add(Entry(second, "after", "end", SubsequentText.Length));
        return page;
    }

    private static JsonNode[] Worker(Parts parts)
    {
        string socket = "ws://" + Second.Authority + "/platform/speech?token=abc";
        return
        [
            new JsonObject { ["method"] = "Network.webSocketCreated", ["params"] = new JsonObject { ["requestId"] = "w2", ["url"] = socket } },
            new JsonObject { ["method"] = "Network.webSocketHandshakeResponseReceived", ["params"] = new JsonObject { ["requestId"] = "w2", ["response"] = new JsonObject { ["status"] = 101, ["requestHeaders"] = new JsonObject { ["Origin"] = parts.HandshakeOrigin } } } },
        ];
    }

    private static JsonObject Logged(double hostMs, string kind, string origin) =>
        new() { ["path"] = "log", ["hostMs"] = hostMs, ["body"] = new JsonObject { ["op"] = "log", ["kind"] = kind, ["details"] = new JsonObject { ["origin"] = origin } } };

    private static JsonObject Entry(string origin, string tag, string type, int charIndex, int? charLength = null, string? error = null) => new()
    {
        ["u"] = tag,
        ["type"] = type,
        ["origin"] = origin,
        ["isTrusted"] = true,
        ["charIndex"] = charIndex,
        ["charLength"] = charLength,
        ["name"] = string.Equals(type, "boundary", StringComparison.Ordinal) ? "word" : null,
        ["error"] = error,
    };

    /// <summary>One synthetic run's variations from a consistent recovery.</summary>
    private sealed class Parts
    {
        internal Placed? Extra { get; init; }

        internal double StoppedMs { get; init; } = 1530;

        internal double? BootShowOverMs { get; init; }

        internal Func<JsonNode, bool>? DropPage { get; init; }

        internal bool StuckAfterError { get; init; }

        internal IReadOnlyList<string> Commands { get; init; } = ["Runtime.enable", "Page.enable", "Runtime.evaluate", "Network.enable"];

        internal string HandshakeOrigin { get; init; } = SpeechExtension.Origin;

        internal Gap? CycleGap { get; init; }

        internal double SubsequentFirstSampleMs { get; init; } = SubsequentSpeakMs + 10;

        internal double RenderLatencyMs { get; init; }
    }

    /// <summary>Extra samples placed in the mix.</summary>
    /// <param name="Ms">The host milliseconds of the first sample.</param>
    /// <param name="Samples">The samples.</param>
    private sealed record Placed(double Ms, float[] Samples);

    /// <summary>The synthetic mixer cycles.</summary>
    /// <param name="Packets">Each cycle's left channel, empty when silent.</param>
    /// <param name="Times">Each cycle's host milliseconds.</param>
    /// <param name="RenderedTimes">The host milliseconds at which each cycle's render finished.</param>
    private sealed record MixedCycles(List<float[]> Packets, List<long> Times, List<double> RenderedTimes);

    /// <summary>A stretch with no mixer cycles.</summary>
    /// <param name="From">The host milliseconds after which cycles stop.</param>
    /// <param name="To">The host milliseconds before which they resume.</param>
    private sealed record Gap(long From, long To);
}
