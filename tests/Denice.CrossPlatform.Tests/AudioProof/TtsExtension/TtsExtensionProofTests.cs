// Copyright (c) Denice.ai. All rights reserved.

using System.Text.Json.Nodes;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.Linux.Browser;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;
using Denice.Desktop.Recording;
using Denice.TestHelpers;
using Microsoft.Extensions.Time.Testing;
using Xunit;
using static Denice.CrossPlatform.Tests.MixerHarness;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The Linux page speech proof's pure parts on every leg: the stub plan, the mix read-back and the verdicts, driven through
/// a whole simulated run of the production speech bridge with the stub engine and no browser.
/// </summary>
public sealed class TtsExtensionProofTests
{
    private const int CycleFrames = 480;
    private static readonly TimeSpan Cycle = TimeSpan.FromMilliseconds(10);
    private static readonly string[] Texts = ["alpha bravo", "echo foxtrot golf", "kilo lima mike"];

    [Fact]
    public void Plan_TiesStartWordsAndEndToSamplesWithANonZeroToneAndSilentGaps()
    {
        StubSpeechPlan plan = StubSpeechPlan.Create("  alpha bravo\tcharlie ");
        Assert.Equal([new StubSpeechPlan.Word(2, 5, 0), new StubSpeechPlan.Word(8, 5, 14400), new StubSpeechPlan.Word(14, 7, 28800)], plan.Words);
        Assert.Equal((3 * StubSpeechPlan.WordFrames) + (2 * StubSpeechPlan.GapFrames), plan.Pcm.Length);
        Assert.Equal(3 * StubSpeechPlan.WordFrames, plan.Pcm.Count(sample => sample != 0));
        Assert.All(plan.Samples.Take(StubSpeechPlan.WordFrames), sample => Assert.Equal(StubSpeechPlan.Peak, Math.Abs(sample)));
        Assert.All(plan.Samples.Skip(StubSpeechPlan.WordFrames).Take(StubSpeechPlan.GapFrames), sample => Assert.Equal(0f, sample));
        Assert.Equal(["start", "word", "word", "word", "end"], plan.Events.Select(item => item.Type));
        Assert.Equal(new StubSpeechPlan.Event("end", 22, null, plan.Pcm.Length - 1), plan.Events[^1]);

        // 440 Hz: the sign flips every 600/11 frames, so 55 positive frames come first, then 54 negative.
        Assert.Equal(55, plan.Pcm.TakeWhile(sample => sample > 0).Count());
        _ = Assert.Throws<ArgumentException>(() => StubSpeechPlan.Create(" \t "));
    }

    [Fact]
    public void Mix_MatchesEachUtterancesToneInOrderAndTimesItsEventSamples()
    {
        StubSpeechPlan first = StubSpeechPlan.Create("alpha");
        StubSpeechPlan second = StubSpeechPlan.Create("bravo charlie");
        float[] mixed = [0f, .. first.Samples, 0f, 0f, .. second.Samples.Take(StubSpeechPlan.WordFrames + StubSpeechPlan.GapFrames + 10)];
        float[][] packets = [.. mixed.Chunk(CycleFrames)];
        long[] times = [.. Enumerable.Range(0, packets.Length).Select(index => 1000L + (index * 10))];
        var mix = StubMix.Analyze([first, second], packets, times);
        Assert.True(mix.Identical);
        Assert.Equal(first.Samples.Length, mix.FramesMixed(0));
        Assert.Equal(StubSpeechPlan.WordFrames + StubSpeechPlan.GapFrames + 10, mix.FramesMixed(1));

        // The first utterance's start is mixed frame 1: packet 0 at 1000 ms, plus 1/48 ms. Its word starts with it.
        Assert.Equal(1000 + (1 / 48.0), mix.EventMixedMilliseconds(0, 0)!.Value, 6);
        Assert.Equal(mix.EventMixedMilliseconds(0, 0), mix.EventMixedMilliseconds(0, 1));
        Assert.Null(mix.EventMixedMilliseconds(1, 3));

        packets[0][1] = -packets[0][1];
        Assert.False(StubMix.Analyze([first, second], packets, times).Identical);
    }

    [Theory]
    [InlineData(480)]
    [InlineData(-480)]
    public void Mix_NamesWhereItFirstLeavesTheTone(int jump)
    {
        // A mix that skips (or repeats) a block of the square tone mid-utterance first differs at the first sample after the
        // cut that is not the plan's; the mismatch names that sample, its plan frame and when it was mixed.
        StubSpeechPlan plan = StubSpeechPlan.Create("one two three four five");
        float[] tone = [.. plan.Samples.Where(sample => sample != 0f)];
        const int Cut = 2000;
        float[] mixed = [.. tone.Take(Cut), .. tone.Skip(Cut + jump).Take(3000)];
        float[][] packets = [.. mixed.Chunk(CycleFrames)];
        long[] times = [.. Enumerable.Range(0, packets.Length).Select(index => 1000L + (index * 10))];
        int first = Enumerable.Range(Cut, mixed.Length - Cut).First(index => !mixed[index].Equals(tone[index]));

        StubMix mix = StubMix.Analyze([plan], packets, times);

        Assert.False(mix.Identical);
        StubMismatch mismatch = Assert.IsType<StubMismatch>(mix.FirstMismatch);
        Assert.Equal((0, first, first, tone[first], mixed[first]), (mismatch.Utterance, mismatch.Frame, mismatch.MixedIndex, mismatch.Expected, mismatch.Actual));
        Assert.Equal(1000 + ((first / CycleFrames) * 10) + ((first % CycleFrames) / 48.0), mismatch.HostMilliseconds, 0.001);
        Assert.Null(StubMix.Analyze([plan], [[.. tone.Take(Cut)]], [1000L]).FirstMismatch);
    }

    [Fact]
    public async Task Verdicts_AcceptAConsistentSimulatedRunAndRejectStubSoundWhilePaused()
    {
        Simulated run = await Simulate();
        JsonObject verdicts = TtsExtensionVerdicts.Evaluate(run.Run);
        Assert.True((bool)verdicts["accept"]!, verdicts.ToJsonString());
        Assert.Equal(3, (int)verdicts["evidence"]!["wordEventsReceived"]!["paused"]!["received"]!);
        Assert.True((int)verdicts["evidence"]!["pause"]!["toneFramesBeforePause"]! > 0);
        Assert.True((int)verdicts["evidence"]!["pause"]!["toneFramesAfterResume"]! > 0);
        JsonArray latencies = verdicts["evidence"]!["eventLatencyMs"]!.AsArray();
        Assert.All(latencies.Where(item => item!["observedToPageMs"] is not null), item => Assert.Equal(12.0, (double)item!["observedToPageMs"]!, 6));
        Assert.All(latencies.Where(item => item!["latencyMs"] is not null), item => Assert.InRange((double)item!["latencyMs"]!, 12.0, 12.0 + 20));

        // One stub sample in a packet mixed while held fails the pause and the sample match.
        double held = (double)verdicts["evidence"]!["pause"]!["heldHostMs"]!;
        run.Log.Packets.Add([0.125f]);
        run.Log.PacketTimes.Add((long)held + 1);
        JsonObject broken = TtsExtensionVerdicts.Evaluate(run.Run);
        Assert.False((bool)broken["verdicts"]!["pauseEffective"]!, broken["evidence"]!["pause"]!.ToJsonString());
        Assert.False((bool)broken["verdicts"]!["stubSamplesInMix"]!);
        Assert.False((bool)broken["accept"]!);
    }

    [Fact]
    public void Evidence_WhenTheExtensionNeverLoads_WritesEveryVerdictFalseWithItsReasonAndTheJournal()
    {
        using TestLayer layer = TestLookup.Begin(Unfaked.Fail);
        _ = layer.FakeFileSystem();
        string directory = ServiceLookup.Get<IDirectoryWriter>().CreateTempSubdirectory("tts-never-loads-");
        var observer = new RecordingSpeechObserver();
        observer.Received("status", null, 0);
        var page = new JsonObject { ["voices"] = new JsonArray(), ["events"] = new JsonArray(), ["error"] = "the extension worker did not report loaded within 20 s" };
        TtsExtensionVerdicts.Run run = TtsExtensionEvidence.Incomplete(observer, new StubSpeechEngine(), "unused", 0, Texts);
        run = new TtsExtensionVerdicts.Run
        {
            Journal = run.Journal, Page = page, Utterances = run.Utterances, Dispatches = run.Dispatches, EngineCancels = 0, Packets = run.Packets, PacketTimes = run.PacketTimes,
            PageOffsetMilliseconds = 0, PageOffsetUncertaintyMilliseconds = 0, Voice = run.Voice, Lang = run.Lang, RealPlaybackConnects = 0, Texts = Texts,
        };
        _ = TtsExtensionEvidence.Write(directory, run, new JsonObject { ["server"] = "pipewire" });

        JsonNode written = JsonNode.Parse(ServiceLookup.Get<IFileReader>().ReadAllText(Path.Combine(directory, TtsExtensionEvidence.VerdictFile)))!;
        string[] names = ["extensionLoaded", "ttsEngineApiPresent", "voiceListed", "onSpeakReached", "pauseResumeDeclarable", "allTrusted", "wordEvents", "pauseEffective", "resumeEffective", "cancelDelivered", "stubSamplesInMix", "noDirectOutput"];
        Assert.False((bool)written["accept"]!);
        Assert.Equal(names, written["verdicts"]!.AsObject().Select(pair => pair.Key));
        Assert.All(names, name => Assert.False((bool)written["verdicts"]![name]!, name));
        Assert.Equal(names, written["reasons"]!.AsObject().Select(pair => pair.Key));
        Assert.EndsWith("; the extension worker did not report loaded within 20 s", (string)written["reasons"]!["extensionLoaded"]!, StringComparison.Ordinal);
        Assert.Equal("pipewire", (string)written["run"]!["server"]!);
        JsonNode relayed = JsonNode.Parse(ServiceLookup.Get<IFileReader>().ReadAllText(Path.Combine(directory, TtsExtensionEvidence.RelayFile)))!;
        Assert.Equal("status", (string)relayed["journal"]![0]!["path"]!);
        Assert.Empty(relayed["dispatches"]!.AsArray());
    }

    [Fact]
    public async Task Connection_IsJudgedFromTheHandshakeTheTokenRequestTheStoredValueAndTheReconnection()
    {
        const string Extension = "chrome-extension://makgjfheponbbjgfklalblldnihdfoco";
        Simulated simulated = await Simulate();
        var journal = (JsonArray)simulated.Run.Journal.DeepClone();
        journal.Add(Connected("http://127.0.0.1:4001"));
        journal.Add(Connected("http://127.0.0.1:4002"));
        JsonNode[] page =
        [
            Event("Network.requestWillBeSent", """{"requestId":"7","documentURL":"http://127.0.0.1:4002/","request":{"url":"http://127.0.0.1:4002/platform/speech/token","headers":{}}}"""),
            Event("Network.requestWillBeSentExtraInfo", """{"requestId":"7","headers":{"sec-fetch-site":"same-origin"}}"""),
            Event("Network.responseReceived", """{"requestId":"7","response":{"status":200,"headers":{"Content-Type":"text/plain"}}}"""),
            Event("Network.requestWillBeSent", """{"requestId":"8","documentURL":"http://127.0.0.1:4002/","request":{"url":"http://127.0.0.1:4002/health","headers":{}}}"""),
        ];
        JsonNode[] worker =
        [
            Event("Network.webSocketCreated", """{"requestId":"1","url":"ws://127.0.0.1:4002/platform/speech?token=x"}"""),
            Event("Network.webSocketWillSendHandshakeRequest", """{"requestId":"1","request":{"headers":{"Origin":"chrome-extension://makgjfheponbbjgfklalblldnihdfoco"}}}"""),
            Event("Network.webSocketHandshakeResponseReceived", """{"requestId":"1","response":{"status":101,"headers":{}}}"""),
        ];
        var connection = new TtsConnectionVerdicts.Connection
        {
            Journal = journal, ExpectedOrigin = Extension, FirstOrigin = "http://127.0.0.1:4001", SecondOrigin = "http://127.0.0.1:4002",
            PageEvents = page, WorkerEvents = worker, WorkerTarget = "service_worker", Storage = JsonNode.Parse("""{"origin":"http://127.0.0.1:4002","tokenLength":32}"""),
        };
        TtsExtensionVerdicts.Run run = With(simulated.Run, connection);
        JsonObject report = TtsExtensionVerdicts.Evaluate(run);
        Assert.True((bool)report["accept"]!, report["reasons"]!.ToJsonString());
        string[] names = ["extensionConnected", "originObserved", "contentScriptRan", "tokenFetchedSameOrigin", "storageWritten", "reconnectedAfterRestart"];
        Assert.All(names, name => Assert.True((bool)report["verdicts"]![name]!, name));
        Assert.Equal(Extension, (string)report["evidence"]!["connection"]!["handshakes"]![0]!["origin"]!);
        Assert.Single(report["evidence"]!["connection"]!["tokenRequests"]!.AsArray());
        Assert.StartsWith("not tested", (string)report["findings"]!["hostPermissionNeeded"]!, StringComparison.Ordinal);

        // A refused handshake from another Origin, a token answer readable cross-origin, and no reconnection each fail.
        worker[1] = Event("Network.webSocketWillSendHandshakeRequest", """{"requestId":"1","request":{"headers":{"origin":"null"}}}""");
        worker[2] = Event("Network.webSocketHandshakeResponseReceived", """{"requestId":"1","response":{"status":403,"headers":{}}}""");
        page[2] = Event("Network.responseReceived", """{"requestId":"7","response":{"status":200,"headers":{"Access-Control-Allow-Origin":"*"}}}""");
        journal.RemoveAt(journal.Count - 1);
        JsonObject broken = TtsExtensionVerdicts.Evaluate(With(simulated.Run, connection));
        Assert.False((bool)broken["accept"]!);
        Assert.False((bool)broken["verdicts"]!["originObserved"]!);
        Assert.False((bool)broken["verdicts"]!["tokenFetchedSameOrigin"]!);
        Assert.False((bool)broken["verdicts"]!["reconnectedAfterRestart"]!);
        Assert.Equal("null", (string)broken["evidence"]!["connection"]!["handshakes"]![0]!["origin"]!);
    }

    [Fact]
    public void Evidence_WhenTheRunIsAbandoned_RecordsTheFailureAndDoesNotAccept()
    {
        using TestLayer layer = TestLookup.Begin(Unfaked.Fail);
        _ = layer.FakeFileSystem();
        string directory = ServiceLookup.Get<IDirectoryWriter>().CreateTempSubdirectory("tts-abandoned-");
        JsonObject report = TtsExtensionEvidence.Write(directory, TtsExtensionEvidence.Incomplete(new RecordingSpeechObserver(), new StubSpeechEngine(), "watchdog: the run did not finish within 120 s", null, Texts), []);
        Assert.False((bool)report["accept"]!);
        Assert.Equal("watchdog: the run did not finish within 120 s", (string)report["evidence"]!["runFailure"]!);
        Assert.Contains("watchdog", (string)report["reasons"]!["voiceListed"]!, StringComparison.Ordinal);
        Assert.True(ServiceLookup.Get<IFileReader>().Exists(Path.Combine(directory, TtsExtensionEvidence.VerdictFile)));
    }

    private static JsonObject Connected(string origin) => new() { ["path"] = "log", ["body"] = new JsonObject { ["op"] = "log", ["kind"] = "connected", ["details"] = new JsonObject { ["origin"] = origin } } };

    private static JsonObject Event(string method, string parameters) => new() { ["method"] = method, ["params"] = JsonNode.Parse(parameters) };

    private static TtsExtensionVerdicts.Run With(TtsExtensionVerdicts.Run run, TtsConnectionVerdicts.Connection connection) => new()
    {
        Journal = connection.Journal, Page = run.Page, Utterances = run.Utterances, Dispatches = run.Dispatches, EngineCancels = run.EngineCancels, Packets = run.Packets,
        PacketTimes = run.PacketTimes, PageOffsetMilliseconds = run.PageOffsetMilliseconds, PageOffsetUncertaintyMilliseconds = run.PageOffsetUncertaintyMilliseconds,
        Voice = run.Voice, Lang = run.Lang, RealPlaybackConnects = run.RealPlaybackConnects, Texts = run.Texts, Connection = connection,
    };

    private static string Type(JsonNode command) => (string)command["type"]!;

    private static Task<Simulated> Simulate()
    {
        // The whole proof without a browser: the production bridge and the stub engine on the mixer core, a fake clock that
        // advances one 10 ms cycle at a time, and a page that receives each dispatched event 12 ms after the bridge saw the
        // mix reach it (page clock = host - 1000 ms).
        using TestLayer layer = TestLookup.Begin(Unfaked.Production);
        var rig = new Rig(layer);
        _ = rig.Link.Handle("""{"op":"log","kind":"loaded","details":{"ttsEngine":true,"onSpeak":true}}""");
        _ = rig.Link.Handle("""{"op":"log","kind":"declared","details":{"ok":true,"reportedEventTypes":["start","word","end","error","pause","resume"]}}""");
        for (int id = 1; id <= 3; id++)
        {
            Speak(rig, id);
        }

        rig.Events.Add(new JsonObject { ["u"] = "cancelled", ["type"] = "error", ["isTrusted"] = true, ["error"] = "interrupted", ["at"] = 0.0 });
        var page = new JsonObject
        {
            ["voices"] = new JsonArray(new JsonObject { ["name"] = StubSpeechEngine.VoiceName, ["lang"] = StubSpeechEngine.VoiceLanguage }),
            ["events"] = rig.Events,
            ["phases"] = new JsonObject { ["whilePaused"] = new JsonObject { ["paused"] = true, ["speaking"] = true } },
            ["pausedResult"] = "end",
            ["cancelledResult"] = "error:interrupted",
        };
        var run = new TtsExtensionVerdicts.Run
        {
            Journal = rig.Observer.Journal(),
            Page = page,
            Utterances = TtsExtensionEvidence.Spoken(rig.Engine),
            Dispatches = rig.Observer.Dispatches,
            EngineCancels = rig.Engine.Cancels,
            Packets = rig.Log.Packets,
            PacketTimes = rig.Log.PacketTimes,
            PageOffsetMilliseconds = Rig.PageOffset,
            PageOffsetUncertaintyMilliseconds = 0.5,
            Voice = StubSpeechEngine.VoiceName,
            Lang = StubSpeechEngine.VoiceLanguage,
            RealPlaybackConnects = 0,
            Texts = Texts,
        };
        return Task.FromResult(new Simulated(run, rig.Log));
    }

    private static void Speak(Rig rig, int id)
    {
        // One cycle at a time; the second utterance is held from cycle 40 to 100, the third stopped at cycle 40.
        string tag = TtsExtensionVerdicts.Tags[id - 1];
        _ = rig.Link.Handle($$$"""{"op":"speak","id":{{{id}}},"utterance":"{{{Texts[id - 1]}}}","options":{"voiceName":"DENICE Stub"}}""");
        bool finished = false;
        for (int step = 0; step < 600 && !finished; step++)
        {
            rig.Render();
            string? control = id switch
            {
                2 when step == 40 => "pause",
                2 when step == 100 => "resume",
                3 when step == 40 => "stop",
                _ => null,
            };
            if (control is not null)
            {
                _ = rig.Link.Handle(new JsonObject { ["op"] = control }.ToJsonString());
            }

            foreach (JsonNode command in rig.Link.TakeDue().Select(message => JsonNode.Parse(message)!))
            {
                if (Type(command) is "finished")
                {
                    finished = true;
                    break;
                }

                string type = Type(command) switch { "word" => "boundary", var other => other };
                SpeechDispatch dispatch = rig.Observer.Dispatches.Single(item => item.Sequence == (int)command["seq"]!);
                rig.Events.Add(new JsonObject
                {
                    ["u"] = tag,
                    ["type"] = type,
                    ["isTrusted"] = true,
                    ["charIndex"] = (int)command["charIndex"]!,
                    ["charLength"] = command["length"]?.DeepClone(),
                    ["name"] = string.Equals(type, "boundary", StringComparison.Ordinal) ? "word" : null,
                    ["at"] = dispatch.Event.Observed + 12 - Rig.PageOffset,
                });
            }
        }

        Assert.True(finished, "utterance " + id + " did not finish");
    }

    private sealed record Simulated(TtsExtensionVerdicts.Run Run, SinkLog Log);

    /// <summary>The simulated run's mixer, fake clock, stub engine, bridge, sink and page events.</summary>
    private sealed class Rig
    {
        internal const double PageOffset = 1000;

        private readonly float[] _left = new float[CycleFrames];
        private readonly float[] _right = new float[CycleFrames];

        /// <summary>Puts the rig's clock, mixer core, stub engine and observer on the run's layer, where the bridge gets them.</summary>
        /// <param name="layer">The simulated run's layer.</param>
        internal Rig(TestLayer layer)
        {
            _ = layer.Use<TimeProvider>(Clock).Use(Core).Use<ISpeechEngine>(Engine).Use<ISpeechBridgeObserver>(Observer);
            Bridge = new SpeechBridge();
            Link = Bridge.Open();
            Sink = LoggingSink.Create(Log);
        }

        internal MixerCore Core { get; } = new();

        internal FakeTimeProvider Clock { get; } = new(DateTimeOffset.MinValue);

        internal StubSpeechEngine Engine { get; } = new();

        internal RecordingSpeechObserver Observer { get; } = new();

        internal SpeechBridge Bridge { get; }

        internal SpeechBridge.Link Link { get; }

        internal SinkLog Log { get; } = new();

        internal IPlatformBrowserAudioSink Sink { get; }

        internal JsonArray Events { get; } = [];

        /// <summary>Renders one cycle at the clock's time, then advances the clock by the cycle and drains the mix.</summary>
        internal void Render()
        {
            long host = FrameClock.Nanoseconds(Clock.GetTimestamp(), Clock.TimestampFrequency);
            Core.RenderCycle(_left, _right, host);
            Clock.Advance(Cycle);
            Core.DrainTo(Sink);
        }
    }
}
