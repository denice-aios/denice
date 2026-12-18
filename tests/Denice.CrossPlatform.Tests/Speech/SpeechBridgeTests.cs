// Copyright (c) Denice.ai. All rights reserved.

using System.Text.Json.Nodes;
using Denice.Abstractions.Contracts;
using Denice.CrossPlatform.Linux.Browser;
using Denice.Desktop.Audio;
using Denice.Desktop.Recording;
using Denice.TestHelpers;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The production Linux speech bridge's messages, event timing, pause, resume and cancel, on the mixer core driven by a
/// fake output: each render cycle is one 10 ms block of 480 frames at a fake clock, so the speech queue's progress is
/// exact. One connection's exchange (<see cref="SpeechBridge.Link"/>) is driven directly, message by message; the last
/// tests run the whole endpoint over an in-memory connection.
/// </summary>
public sealed class SpeechBridgeTests
{
    private const int CycleFrames = SpeechUtterance.BlockFrames;
    private static readonly TimeSpan Cycle = TimeSpan.FromMilliseconds(10);

    [Fact]
    public async Task Speak_SendsStartAtTheFirstMixedSampleEachWordAtItsOffsetAndEndAfterTheLast()
    {
        using var rig = new Rig();
        Assert.Null(rig.Speak(1, "alpha bravo"));
        Assert.Equal(24000, rig.Core.SpeechFramesQueued);
        Assert.Empty(rig.Link.TakeDue());

        rig.Render(1);
        Assert.Equal(["start", "word"], await rig.Drain(1));
        Assert.Equal(0, rig.Observer.Dispatches[1].Event.CharIndex);
        Assert.Equal(5, rig.Observer.Dispatches[1].Event.Length);

        // The second word starts at frame 14400, the end of cycle 30: it is due once cycle 31 mixes it.
        rig.Render(29);
        Assert.Empty(await rig.Drain(1));
        rig.Render(1);
        Assert.Equal(["word"], await rig.Drain(1));
        Assert.Equal((6, 5), (rig.Observer.Dispatches[2].Event.CharIndex, rig.Observer.Dispatches[2].Event.Length));

        // The last of 24000 frames is mixed in cycle 50.
        rig.Render(18);
        Assert.Empty(await rig.Drain(1));
        rig.Render(1);
        Assert.Equal(["end"], await rig.Drain(1));
        Assert.Equal(11, rig.Observer.Dispatches[3].Event.CharIndex);
        Assert.Equal(new Finished(1, "ended"), rig.LastFinished);
        Assert.Equal(24000, rig.Core.SpeechFramesMixed);
        Assert.Equal([1, 2, 3, 4], rig.Observer.Dispatches.Select(dispatch => dispatch.Sequence));
        Assert.Equal(new SpeechRequest(1, "alpha bravo", "DENICE Stub", "en-US", 1.5, 0.5, 0.25), rig.Engine.Requests[0]);
        Assert.Null(rig.Core.Failure);
    }

    [Fact]
    public async Task Pause_HoldsTheSpeechAndIsSentOnceTheMixIsSilentWithNoWordWhileHeld()
    {
        using var rig = new Rig();
        _ = rig.Speak(1, "alpha bravo");
        rig.Render(5);
        Assert.Equal(["start", "word"], await rig.Drain(1));
        rig.Send("pause");
        double requested = rig.Now;
        long mixed = rig.Core.SpeechFramesMixed;

        // The hold takes effect at the block boundary, at once here; the pause waits for two silent cycles.
        Assert.Empty(await rig.Drain(1));
        rig.Render(1);
        Assert.Empty(await rig.Drain(1));
        rig.Render(1);
        Assert.Equal(["pause"], await rig.Drain(1));
        Assert.Equal(requested, rig.Observer.Dispatches[^1].Event.Observed);
        Assert.Equal(0, rig.Observer.Dispatches[^1].Event.CharIndex);

        // Held past the second word's offset: nothing is mixed and no word is sent.
        rig.Render(40);
        Assert.Empty(await rig.Drain(1));
        Assert.Equal(mixed, rig.Core.SpeechFramesMixed);

        rig.Send("resume");
        rig.Render(30);
        Assert.Equal(["resume", "word"], await rig.Drain(1));
        Assert.Equal(rig.Now - (30 * Cycle.TotalMilliseconds), rig.Observer.Dispatches[^2].Event.Observed);
        rig.Render(20);
        Assert.Equal(["end"], await rig.Drain(1));
        Assert.Equal(24000, rig.Core.SpeechFramesMixed);
    }

    [Fact]
    public async Task Resume_BeforeThePauseWasSent_SendsTheDueWordsThenPauseThenResume()
    {
        using var rig = new Rig();
        _ = rig.Speak(1, "alpha bravo");
        rig.Render(1);
        rig.Send("pause");
        rig.Send("resume");
        Assert.Equal(["start", "word", "pause", "resume"], await rig.Drain(1));
        rig.Send("resume");
        Assert.Empty(await rig.Drain(1));
    }

    [Fact]
    public async Task Stop_DiscardsTheQueuedSpeechCancelsTheEngineAndFinishesWithNoFurtherEvent()
    {
        using var rig = new Rig();
        _ = rig.Speak(1, "alpha bravo");
        rig.Render(3);
        _ = await rig.Drain(1);
        rig.Send("stop");
        Assert.Equal(1, rig.Engine.Cancels);
        Assert.Empty(await rig.Drain(1));
        Assert.Equal(new Finished(1, "stopped"), rig.LastFinished);

        rig.Render(1);
        Assert.Equal(rig.Core.SpeechFramesQueued, rig.Core.SpeechFramesDone);
        Assert.Equal(3 * CycleFrames, rig.Core.SpeechFramesMixed);

        // A second stop has nothing to cancel.
        rig.Send("stop");
        Assert.Equal(1, rig.Engine.Cancels);
        Assert.Null(rig.Core.Failure);
    }

    [Fact]
    public async Task Sink_AfterTheUtteranceStopped_QueuesNothing()
    {
        var engine = new ScriptedEngine();
        using var rig = new Rig(engine);
        _ = rig.Speak(1, "alpha");
        engine.Sink!.OnSamples(new short[1000], MixerCore.SampleRate);
        rig.Send("stop");
        engine.Sink.OnSamples(new short[1000], MixerCore.SampleRate);
        engine.Sink.OnWord(0, 0, 5);
        engine.Sink.OnEnd();
        Assert.Equal(1000, rig.Core.SpeechFramesQueued);
        Assert.Equal(1, engine.Cancels);
    }

    [Fact]
    public async Task Speak_ConvertsTheEngineRateToTheMixerRateAndScalesWordOffsets()
    {
        var engine = new ScriptedEngine();
        using var rig = new Rig(engine);
        _ = rig.Speak(1, "one two");
        engine.Sink!.OnWord(0, 0, 3);
        engine.Sink.OnWord(1200, 4, 3);
        engine.Sink.OnSamples(Enumerable.Repeat((short)16384, 2400).ToArray(), 24000);
        engine.Sink.OnEnd();
        Assert.InRange(rig.Core.SpeechFramesQueued, 4797, 4800);

        // The second word's 24 kHz offset 1200 is mixer frame 2400, the end of cycle 5.
        rig.Render(5);
        Assert.Equal(0.5f, rig.Left[0], 3);
        Assert.Equal(["start", "word"], await rig.Drain(1));
        rig.Render(1);
        Assert.Equal(["word"], await rig.Drain(1));
        rig.Render(5);
        Assert.Equal(["end"], await rig.Drain(1));
    }

    [Fact]
    public async Task Speak_WithNoSamples_SendsStartWordsAndEndAtOnce()
    {
        var engine = new ScriptedEngine();
        using var rig = new Rig(engine);
        _ = rig.Speak(1, "quiet");
        engine.Sink!.OnWord(9600, 0, 5);
        engine.Sink.OnEnd();
        Assert.Equal(["start", "word", "end"], await rig.Drain(1));
    }

    [Fact]
    public async Task EngineError_IsSentAsAnErrorEventAndReportedAsAnAudioFailure()
    {
        var engine = new ScriptedEngine();
        using var rig = new Rig(engine);
        _ = rig.Speak(1, "alpha");
        engine.Sink!.OnSamples(new short[960], MixerCore.SampleRate);
        engine.Sink.OnError("the helper exited");
        Assert.Equal(["error"], await rig.Drain(1));
        Assert.Equal("the helper exited", rig.Observer.Dispatches[^1].Event.Message);
        Assert.Equal(new Finished(1, "error"), rig.LastFinished);
        Assert.Equal("Linux page speech failed: the helper exited", rig.Core.Failure);
        rig.Render(1);
        Assert.Equal(0, rig.Core.SpeechFramesMixed);
    }

    [Fact]
    public async Task TheShippedEngine_OffersNoVoiceAndFailsAnUtteranceAtOnce()
    {
        using var engine = new NoSpeechEngine();
        using var rig = new Rig(engine);
        Assert.Empty(engine.Voices);
        _ = rig.Speak(1, "alpha");
        Assert.Equal(["error"], await rig.Drain(1));
        Assert.Equal("Linux page speech failed: No speech engine is installed.", rig.Core.Failure);
        engine.Cancel();
    }

    [Fact]
    public async Task EngineError_ThrownBySpeakOrARateChange_FailsTheUtterance()
    {
        var engine = new ScriptedEngine { Throw = new InvalidOperationException("no helper") };
        using var rig = new Rig(engine);
        _ = rig.Speak(1, "alpha");
        Assert.Equal(["error"], await rig.Drain(1));
        Assert.Equal("Linux page speech failed: no helper", rig.Core.Failure);

        var changing = new ScriptedEngine();
        using var second = new Rig(changing);
        _ = second.Speak(1, "alpha");
        changing.Sink!.OnSamples(new short[10], 22050);
        changing.Sink.OnSamples(new short[10], 16000);
        Assert.Equal(["error"], await second.Drain(1));
        Assert.Contains("changed its sample rate from 22050 to 16000 Hz", second.Core.Failure, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Speak_WhileAnotherUtteranceSounds_StopsIt()
    {
        var engine = new ScriptedEngine();
        using var rig = new Rig(engine);
        _ = rig.Speak(1, "first");
        engine.Sink!.OnSamples(new short[4800], MixerCore.SampleRate);
        SpeechUtterance first = engine.Sink;
        _ = rig.Speak(2, "second");
        Assert.Equal(1, engine.Cancels);
        Assert.Empty(await rig.Drain(1));
        Assert.Equal(new Finished(1, "stopped"), rig.LastFinished);
        first.OnSamples(new short[4800], MixerCore.SampleRate);
        Assert.Equal(4800, rig.Core.SpeechFramesQueued);
    }

    [Fact]
    public void Messages_UnknownOperationsAndBadJsonAreRejectedWithoutEffectAndKeepaliveIsIgnored()
    {
        using var rig = new Rig();
        Assert.Equal("unknown operation dance", (string)JsonNode.Parse(rig.Link.Handle("""{"op":"dance","id":4}""")!)!["error"]!);
        Assert.Equal(4, (int)JsonNode.Parse(rig.Link.Handle("""{"op":"dance","id":4}""")!)!["id"]!);
        Assert.Contains("not JSON", (string)JsonNode.Parse(rig.Link.Handle("{")!)!["error"]!, StringComparison.Ordinal);
        Assert.Equal("rejected", (string)JsonNode.Parse(rig.Link.Handle("{")!)!["type"]!);
        Assert.Null(rig.Send("keepalive"));
        rig.Send("pause");
        rig.Send("resume");
        Assert.Empty(rig.Link.TakeDue());
        Assert.False(rig.Link.Busy);
        Assert.Empty(rig.Engine.Requests);
        Assert.Equal(["dance", "dance", "keepalive", "pause", "resume"], rig.Observer.Journal().Select(entry => (string)entry!["path"]!));
        Assert.Null(rig.Core.Failure);
    }

    [Fact]
    public void Log_WhenTheExtensionCouldNotDeclareItsVoices_ReportsPageSpeechUnavailable()
    {
        using var rig = new Rig();
        Assert.Null(rig.Link.Handle("""{"op":"log","kind":"declared","details":{"ok":true}}"""));
        Assert.Null(rig.Core.Failure);
        Assert.Null(rig.Link.Handle("""{"op":"log","kind":"declared","details":{"ok":false,"error":"updateVoices is not a function"}}"""));
        Assert.Equal("Linux page speech unavailable: the speech extension could not declare its voices: updateVoices is not a function", rig.Core.Failure);
    }

    [Fact]
    public async Task Stop_WhenTheBrowserCloses_EndsTheUtteranceAndRejectsNewSpeech()
    {
        using var rig = new Rig();
        _ = rig.Speak(1, "alpha bravo");
        rig.Bridge.Stop();
        Assert.Equal(1, rig.Engine.Cancels);
        Assert.Empty(await rig.Drain(1));
        Assert.Equal(new Finished(1, "stopped"), rig.LastFinished);
        JsonNode rejected = JsonNode.Parse(rig.Speak(2, "again")!)!;
        Assert.Equal(("rejected", 2, "page speech has ended"), ((string)rejected["type"]!, (int)rejected["id"]!, (string)rejected["error"]!));
    }

    [Fact]
    public void Close_StopsTheUtteranceItsConnectionStartedAndCancelsTheEngine()
    {
        using var rig = new Rig();
        _ = rig.Speak(1, "alpha bravo");
        rig.Render(3);
        Assert.True(rig.Link.Busy);
        rig.Link.Close();
        Assert.Equal(1, rig.Engine.Cancels);
        Assert.False(rig.Link.Busy);
        rig.Render(1);
        Assert.Equal(rig.Core.SpeechFramesQueued, rig.Core.SpeechFramesDone);

        // A connection that started nothing stops nothing when it closes.
        _ = rig.Bridge.Open().Handle("""{"op":"speak","id":1,"utterance":"bravo"}""");
        rig.Bridge.Open().Close();
        Assert.Equal(1, rig.Engine.Cancels);
    }

    [Fact]
    public void Endpoint_IsSpeechWithTheRunsTokenAndOnlyThePinnedExtensionOrigin()
    {
        using var rig = new Rig();
        ApplicationEndpoint endpoint = rig.Bridge.Endpoint(Rig.Token);
        Assert.Equal("speech", endpoint.Name);
        Assert.Equal(Rig.Token, endpoint.Token);
        Assert.Equal(["chrome-extension://makgjfheponbbjgfklalblldnihdfoco"], endpoint.AllowedOrigins);
        JsonNode voices = JsonNode.Parse(SpeechBridge.Link.Voices())!;
        Assert.Equal("voices", (string)voices["type"]!);
        Assert.Equal([(StubSpeechEngine.VoiceName, StubSpeechEngine.VoiceLanguage)], voices["voices"]!.AsArray().Select(voice => ((string)voice!["name"]!, (string)voice["lang"]!)));
    }

    [Fact]
    public async Task RunAsync_SendsTheVoicesThenPushesEachEventAsTheMixReachesItAndStopsOnCloseOfThePeer()
    {
        // The bridge's pump steps and the test's polls end at once on a clock that stands still, so no deadline passes on a slow host.
        InstantWaitClock clock = InstantWaitClock.Create();
        var core = new MixerCore();
        using var engine = new StubSpeechEngine();
        var observer = new RecordingSpeechObserver();
        using TestLayer layer = TestLookup.Begin(Unfaked.Fail).RecordsCallbackFailures().Use<TimeProvider>(clock).Use(core).Shared<IMixer>(l => l.Get<MixerCore>()).Use<ISpeechEngine>(engine).Use<ISpeechBridgeObserver>(observer);
        var bridge = new SpeechBridge();
        var connection = MemoryConnection.Create(clock);
        Task running = bridge.RunAsync(connection.Connection, CancellationToken.None);
        Assert.Equal("voices", (string)JsonNode.Parse((await connection.NextAsync())!)!["type"]!);

        connection.Deliver("""{"op":"speak","id":1,"utterance":"alpha"}""");
        await WaitUntil(clock, () => core.SpeechFramesQueued > 0);
        var left = new float[CycleFrames];
        var right = new float[CycleFrames];
        var types = new List<string>();
        while (!types.Contains("finished"))
        {
            core.RenderCycle(left, right, 0);
            if (await connection.NextAsync(TimeSpan.FromMilliseconds(50)) is { } pushed)
            {
                types.Add((string)JsonNode.Parse(pushed)!["type"]!);
            }
        }

        Assert.Equal(["start", "word", "end", "finished"], types);
        Assert.Equal(3, observer.Dispatches.Count);

        // A second utterance still sounding when the peer closes is stopped with its engine.
        connection.Deliver("""{"op":"speak","id":2,"utterance":"bravo"}""");
        await WaitUntil(clock, () => engine.Requests.Count == 2);
        connection.Deliver(null);
        await running.WaitAsync(TimeSpan.FromSeconds(10), clock);
        Assert.Equal(1, engine.Cancels);
        Assert.Equal(["speak", "speak"], observer.Journal().Select(entry => (string)entry!["path"]!));
    }

    [Fact]
    public async Task RunAsync_EndsWhenCancelledAndStopsItsUtterance()
    {
        // The bridge's pump steps and the test's polls end at once on a clock that stands still, so no deadline passes on a slow host.
        InstantWaitClock clock = InstantWaitClock.Create();
        using var engine = new StubSpeechEngine();
        using TestLayer layer = TestLookup.Begin(Unfaked.Fail).RecordsCallbackFailures().Use<TimeProvider>(clock).Use(new MixerCore()).Shared<IMixer>(l => l.Get<MixerCore>()).Use<ISpeechEngine>(engine).Use<ISpeechBridgeObserver>(new NoSpeechBridgeObserver());
        var bridge = new SpeechBridge();
        var connection = MemoryConnection.Create(clock);
        using var detach = new CancellationTokenSource();
        Task running = bridge.RunAsync(connection.Connection, detach.Token);
        _ = await connection.NextAsync();
        connection.Deliver("""{"op":"speak","id":1,"utterance":"alpha bravo"}""");
        await WaitUntil(clock, () => engine.Requests.Count == 1);
        await detach.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running.WaitAsync(TimeSpan.FromSeconds(10), clock));
        Assert.Equal(1, engine.Cancels);
    }

    private static async Task WaitUntil(TimeProvider clock, Func<bool> done)
    {
        long started = clock.GetTimestamp();
        while (!done())
        {
            Assert.True(clock.GetElapsedTime(started) < TimeSpan.FromSeconds(10), "the bridge did not act within 10 s");
            await Task.Delay(TimeSpan.FromMilliseconds(1), clock).ConfigureAwait(false);
        }
    }

    /// <summary>A finished message: the utterance and why it is over.</summary>
    private sealed record Finished(int Utterance, string Reason);

    /// <summary>A scripted engine: it keeps the utterance so the test delivers the output itself, or throws from Speak.</summary>
    private sealed class ScriptedEngine : ISpeechEngine
    {
        public IReadOnlyList<SpeechVoice> Voices { get; } = [new SpeechVoice("Scripted", "en-GB")];

        internal SpeechUtterance? Sink { get; private set; }

        internal Exception? Throw { get; init; }

        internal int Cancels { get; private set; }

        public void Speak(SpeechRequest request, SpeechUtterance utterance)
        {
            Sink = utterance;
            if (Throw is not null)
            {
                throw Throw;
            }
        }

        public void Cancel() => Cancels++;

        public void Dispose()
        {
        }
    }

    /// <summary>
    /// The mixer core, its fake output and clock, the engine, the bridge, one connection's link and the observer. It begins
    /// the test's layer, which gives the bridge its mixer, clock, engine and observer, and ends it when disposed.
    /// </summary>
    private sealed class Rig : IDisposable
    {
        internal const string Token = "0123456789abcdef0123456789abcdef";

        private readonly float[] _right = new float[CycleFrames];
        private readonly TestLayer _layer;

        internal Rig(ISpeechEngine? engine = null)
        {
            EngineUnderTest = engine ?? Engine;
            _layer = TestLookup.Begin(Unfaked.Fail).RecordsCallbackFailures().Use<TimeProvider>(Clock).Use(Core).Shared<IMixer>(l => l.Get<MixerCore>()).Use(EngineUnderTest).Use<ISpeechBridgeObserver>(Observer);
            Link = Bridge.Open();
        }

        internal MixerCore Core { get; } = new();

        internal FakeTimeProvider Clock { get; } = new(DateTimeOffset.MinValue);

        internal StubSpeechEngine Engine { get; } = new();

        internal ISpeechEngine EngineUnderTest { get; }

        internal RecordingSpeechObserver Observer { get; } = new();

        internal SpeechBridge Bridge { get; } = new();

        internal SpeechBridge.Link Link { get; }

        internal float[] Left { get; } = new float[CycleFrames];

        internal double Now => Clock.GetTimestamp() * (1000.0 / Clock.TimestampFrequency);

        internal Finished? LastFinished { get; private set; }

        public void Dispose()
        {
            _layer.Dispose();
            Engine.Dispose();
        }

        internal string? Speak(int id, string text) =>
            Link.Handle(new JsonObject { ["op"] = "speak", ["id"] = id, ["utterance"] = text, ["options"] = new JsonObject { ["voiceName"] = "DENICE Stub", ["lang"] = "en-US", ["rate"] = 1.5, ["pitch"] = 0.5, ["volume"] = 0.25 } }.ToJsonString());

        internal string? Send(string operation) => Link.Handle(new JsonObject { ["op"] = operation }.ToJsonString());

        /// <summary>Takes the utterance's events due now, in order; a finished message is kept in <see cref="LastFinished"/>.</summary>
        internal Task<List<string>> Drain(int id)
        {
            var types = new List<string>();
            foreach (string message in Link.TakeDue())
            {
                JsonNode pushed = JsonNode.Parse(message)!;
                Assert.Equal(id, (int)pushed["id"]!);
                string type = (string)pushed["type"]!;
                if (string.Equals(type, "finished", StringComparison.Ordinal))
                {
                    LastFinished = new Finished(id, (string)pushed["reason"]!);
                }
                else
                {
                    types.Add(type);
                }
            }

            return Task.FromResult(types);
        }

        internal void Render(int cycles)
        {
            for (int index = 0; index < cycles; index++)
            {
                long host = FrameClock.Nanoseconds(Clock.GetTimestamp(), Clock.TimestampFrequency);
                Core.RenderCycle(Left, _right, host);
                Clock.Advance(Cycle);
            }
        }
    }
}
