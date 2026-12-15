// Copyright (c) Denice.ai. All rights reserved.

using System.Text.Json.Nodes;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.Linux.Browser;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;
using Denice.TestHelpers;
using Xunit;
using Xunit.Abstractions;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The Linux page speech proof of the production speech bridge on DENICE's application server (linux-speech-route),
/// run only when selected by category (Category=Proof) and run alone (Category=AudioRedirectionTtsExtension) by
/// eng/audio-proof/linux/run-pass.sh in a container whose sinks are all null sinks. A real application session
/// (<see cref="RestartingApplication"/> over the real supervisor) serves the production page speech, attached as the
/// WebSocket endpoint "speech" with the test-only stub engine after the mixer starts and before the browser starts, as the
/// Linux desktop does. The product's redirected browser loads the shipped speech extension and starts on the application
/// page: the extension's content script reads the token same-origin and stores it, and its worker connects, declares the
/// voice "DENICE Stub" and relays chrome.ttsEngine to the bridge. The proof then forces one server restart (the old server
/// stops, closing the connection; a new one is ready on a new port), navigates the page to the new address as the desktop's
/// page follower would, waits for the worker to reconnect, and has the application page speak, pause, resume and cancel
/// with that voice. DevTools records the page's and the worker's Network events and the worker's stored value. Every
/// verdict, the 12 speech verdicts and the connection verdicts, is written to tts-extension.json, and the bridge's journal
/// to tts-relay.json, in DENICE_AUDIO_PROOF_OUT: after a normal run, after a failed step, and, if the run has not finished
/// within <see cref="Watchdog"/>, by the watchdog, which then ends the test host.
/// </summary>
public sealed class AudioRedirectionTtsExtensionTests
{
    private static readonly string[] Texts = ["alpha bravo charlie delta", "echo foxtrot golf hotel india juliet", "kilo lima mike november oscar papa"];

    /// <summary>
    /// The whole run's bound, past the driver's own (30 s to load, 20 s for each connection, 15 s for the restart, a 60 s
    /// case, 15 s to close): a normal run takes about 30 s, so only a call that never returns (CEF's start) reaches it.
    /// </summary>
    private static readonly TimeSpan Watchdog = TimeSpan.FromSeconds(200);

    private static readonly TimeSpan ConnectLimit = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan StepLimit = TimeSpan.FromSeconds(15);

    private readonly ITestOutputHelper _output;
    private readonly List<string> _progress = [];
    private readonly Observed _observed = new();
    private int _written;

    /// <summary>Initializes a new instance of the <see cref="AudioRedirectionTtsExtensionTests"/> class.</summary>
    /// <param name="output">The evidence log.</param>
    public AudioRedirectionTtsExtensionTests(ITestOutputHelper output) => _output = output;

    [Fact]
    [Trait("Category", "AudioRedirectionTtsExtension")]
    [Trait("Category", "Proof")]
    public void ExtensionTtsEngineSpeaksThroughTheMixerOverTheApplicationServerAndReconnectsAfterARestart()
    {
        // The whole process's layer: PulseAudio and ALSA callbacks and Chromium's audio threads see what the run puts on it.
        using TestLayer t = TestLookup.BeginForProcess(Unfaked.Production);
        TimeProvider clock = ServiceLookup.Get<TimeProvider>();
        string directory = ServiceLookup.Get<IEnvironment>().GetEnvironmentVariable("DENICE_AUDIO_PROOF_OUT") ?? Path.Combine(ServiceLookup.Get<IEnvironment>().GetBaseDirectory(), "audio-proof");
        bool server = !string.Equals(ServiceLookup.Get<IEnvironment>().GetEnvironmentVariable("DENICE_AUDIO_SERVER"), "none", StringComparison.Ordinal);
        ServiceLookup.Get<IDirectoryWriter>().CreateDirectory(directory);
        using var engine = new StubSpeechEngine();
        var observer = new RecordingSpeechObserver();
        using ITimer watchdog = clock.CreateTimer(_ => Abandon(directory, observer, engine, server), null, Watchdog, Timeout.InfiniteTimeSpan);

        // The product's output selection: DENICE's libpulse stream when a PulseAudio-compatible server answers, else ALSA.
        // The run's layer: the redirected browser, and the production page speech over the test-only stub engine with the
        // recording observer.
        AudioRedirectionProofTests.UseRedirectedBrowser(t, redirected: true);
        t.Use<ISpeechEngine>(engine);
        t.Use<ISpeechBridgeObserver>(observer);
        t.Shared<IPageSpeech>(_ => new PageSpeech());
        BrowserMixer audio = ServiceLookup.Get<BrowserMixer>();
        var application = RestartingApplication.Create();
        IPageSpeech speech = ServiceLookup.Get<IPageSpeech>();
        AudioProofDriver.Evidence? evidence = null;
        string? failure = null;
        JsonObject? report;
        try
        {
            evidence = Execute(directory, audio, speech, application, observer);
        }
        catch (Exception error)
        {
            // Recorded for the verdict file, then the test fails with the run's own exception.
            failure = error.ToString();
            Stage(directory, "run failed: " + error.Message);
            throw;
        }
        finally
        {
            // After the browser has shut down (the driver's last step): page speech is detached, then the mixer released.
            speech.Shutdown();
            application.Session.RequestStop();
            audio.Dispose();
            _ = watchdog.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            report = WriteVerdicts(directory, observer, engine, server, evidence, failure);
        }

        if (report is null)
        {
            return;
        }

        Assert.Null(ServiceLookup.Get<MixerCore>().Failure);
        Assert.True((bool)report["accept"]!, report["verdicts"]!.ToJsonString() + " " + report["reasons"]!.ToJsonString());
    }

    private static long? PlaybackConnects(bool server) => server ? AudioProofLog.Installed().Counter("real playback connects") : null;

    private static string Origin(Uri address) => address.GetLeftPart(UriPartial.Authority);

    private static TtsExtensionVerdicts.Run Complete(AudioProofDriver.Evidence evidence, RecordingSpeechObserver observer, StubSpeechEngine engine, bool server, TtsConnectionVerdicts.Connection connection) => new()
    {
        Journal = observer.Journal(),
        Page = Page(evidence),
        Utterances = TtsExtensionEvidence.Spoken(engine),
        Dispatches = observer.Dispatches,
        EngineCancels = engine.Cancels,
        Packets = evidence.Log.Packets,
        PacketTimes = evidence.Log.PacketTimes,
        PageOffsetMilliseconds = evidence.PageOffsetMilliseconds,
        PageOffsetUncertaintyMilliseconds = evidence.PageOffsetUncertaintyMilliseconds,
        Voice = StubSpeechEngine.VoiceName,
        Lang = StubSpeechEngine.VoiceLanguage,
        RealPlaybackConnects = PlaybackConnects(server),
        Texts = Texts,
        Connection = connection,
    };

    private static JsonNode? Page(AudioProofDriver.Evidence? evidence) => evidence is not null && evidence.Results.TryGetValue("ttsExtension", out string? page) ? JsonNode.Parse(page) : null;

    private static bool ConnectedTo(RecordingSpeechObserver observer, string? origin) =>
        observer.Journal().Any(entry => string.Equals(entry?["body"]?["kind"]?.ToString(), "connected", StringComparison.Ordinal) && string.Equals(entry?["body"]?["details"]?["origin"]?.ToString(), origin, StringComparison.Ordinal));

    private static JsonObject Facts(string? output, AudioProofDriver.Evidence? evidence, MixerCore core, StubSpeechEngine engine) => new()
    {
        ["server"] = ServiceLookup.Get<IEnvironment>().GetEnvironmentVariable("DENICE_AUDIO_SERVER"),
        ["output"] = output,
        ["bridge"] = "production PageSpeech/SpeechBridge attached to the real application server, with the test-only stub engine",
        ["extensionDirectory"] = Path.Combine(ServiceLookup.Get<IEnvironment>().GetBaseDirectory(), SpeechExtension.DirectoryName),
        ["extensionId"] = SpeechExtension.Id,
        ["switches"] = new JsonArray($"--load-extension={Path.Combine(ServiceLookup.Get<IEnvironment>().GetBaseDirectory(), SpeechExtension.DirectoryName)}", "--disable-features=DisableLoadExtensionCommandLineSwitch", "(no --enable-speech-dispatcher)"),
        ["engineDisposed"] = engine.Disposed,
        ["ready"] = evidence?.Results.GetValueOrDefault("ready"),
        ["closed"] = evidence?.Results.GetValueOrDefault("closed"),
        ["cpuPaints"] = evidence?.CpuPaints,
        ["mixerFailure"] = core.Failure,
        ["speechFramesQueued"] = core.SpeechFramesQueued,
        ["speechFramesMixed"] = core.SpeechFramesMixed,
        ["sinkErrors"] = evidence is null ? null : new JsonArray([.. evidence.Log.Errors.Select(error => JsonValue.Create(error))]),
        ["redirectedPlaybackConnects"] = AudioProofLog.Installed().Counter("redirected playback connects"),
        ["redirectedStreamsOpenAfterShutdown"] = ServiceLookup.Get<IBrowserAudioRedirection>().OpenStreams,
        ["counters"] = AudioProofLog.Installed().CounterReport,
        ["pageResult"] = Page(evidence),
    };

    private JsonObject? WriteVerdicts(string directory, RecordingSpeechObserver observer, StubSpeechEngine engine, bool server, AudioProofDriver.Evidence? evidence, string? failure)
    {
        // Written once, on every path: the watchdog may have written it already.
        if (Interlocked.Exchange(ref _written, 1) != 0)
        {
            return null;
        }

        TtsConnectionVerdicts.Connection connection = Connection(observer);
        TtsExtensionVerdicts.Run run = evidence is null ? TtsExtensionEvidence.Incomplete(observer, engine, failure ?? "the run ended without evidence", PlaybackConnects(server), Texts, connection) : Complete(evidence, observer, engine, server, connection);
        JsonObject report = TtsExtensionEvidence.Write(directory, run, Facts(AudioRedirectionProofTests.MixerOutputNote(), evidence, ServiceLookup.Get<MixerCore>(), engine));
        Stage(directory, "verdicts: " + report["verdicts"]!.ToJsonString());
        return report;
    }

    private TtsConnectionVerdicts.Connection Connection(RecordingSpeechObserver observer) => new()
    {
        Journal = observer.Journal(),
        ExpectedOrigin = SpeechExtension.Origin,
        FirstOrigin = _observed.FirstOrigin,
        SecondOrigin = _observed.SecondOrigin,
        PageEvents = _observed.PageEvents,
        WorkerEvents = _observed.WorkerEvents,
        WorkerTarget = _observed.WorkerTarget,
        Storage = _observed.Storage,
    };

    private AudioProofDriver.Evidence Execute(string directory, BrowserMixer audio, IPageSpeech speech, RestartingApplication application, RecordingSpeechObserver observer)
    {
        TimeProvider clock = ServiceLookup.Get<TimeProvider>();
        audio.Start(clock);
        Stage(directory, "mixer output started: " + AudioRedirectionProofTests.MixerOutputNote());
        application.Session.Start();
        Uri first = RestartingApplicationTests.ReadyAsync(application.Session, clock, null).GetAwaiter().GetResult();
        _observed.FirstOrigin = Origin(first);
        Stage(directory, "application server ready at " + first);

        // As the Linux desktop does: page speech is attached after the mixer starts and before the browser starts.
        speech.Start(application.Session, clock);
        if (speech.ExtensionDirectory is null)
        {
            throw new InvalidOperationException("page speech did not attach: " + ServiceLookup.Get<MixerCore>().Failure);
        }

        IPlatformBrowser browser = ServiceLookup.Get<IPlatformBrowser>();
        return AudioProofDriver.Drive(browser, ServiceLookup.Get<MixerCore>(), first, text => Stage(directory, text), null, null, driving => Steps(driving, application, observer));
    }

    private void Steps(AudioProofDriver.Driving driving, RestartingApplication application, RecordingSpeechObserver observer)
    {
        // The page's Network events show the content script's same-origin requests on the next application page.
        _ = driving.Await(driving.Session.SendAsync("Network.enable", [], StepLimit));
        using (DevToolsSession? worker = AttachWorker(driving))
        {
            driving.PumpUntil(ConnectLimit, () => ConnectedTo(observer, _observed.FirstOrigin) && observer.Logged("declared"));
            driving.Stage($"first connection: {ConnectedTo(observer, _observed.FirstOrigin)}; voice declared: {observer.Logged("declared")}");

            // One forced server restart: the old server stops, closing the worker's socket; the new one is on a new port.
            driving.Await(application.Restart().WaitAsync(StepLimit, driving.Clock));
            Uri second = driving.Await(RestartingApplicationTests.ReadyAsync(application.Session, driving.Clock, new Uri(_observed.FirstOrigin! + "/")));
            _observed.SecondOrigin = Origin(second);
            driving.Stage("server restarted at " + second);

            // The desktop's page follower navigates to each new ready address; here the driver does.
            driving.Await(driving.Session.NavigateAsync(second, StepLimit));
            driving.PumpUntil(ConnectLimit, () => ConnectedTo(observer, _observed.SecondOrigin));
            driving.Stage("reconnected after the restart: " + ConnectedTo(observer, _observed.SecondOrigin));
            if (worker is not null)
            {
                string stored = driving.Await(worker.EvaluateAsync("chrome.storage.local.get('denice').then(v => ({ origin: v.denice ? v.denice.origin : null, tokenLength: v.denice && v.denice.token ? v.denice.token.length : 0 }))", StepLimit));
                _observed.Storage = JsonNode.Parse(stored);
                _observed.WorkerEvents = worker.Events;
            }

            driving.MeasurePageClock();
            _ = driving.Evaluate("define", TtsExtensionScript.Define);
            var spec = new JsonObject { ["voice"] = StubSpeechEngine.VoiceName, ["texts"] = new JsonArray([.. Texts.Select(text => JsonValue.Create(text))]) };
            _ = driving.Evaluate("ttsExtension", $"ttsExtension({spec.ToJsonString()})");
            _observed.PageEvents = driving.Session.Events;
            if (worker is not null)
            {
                _ = driving.Await(worker.SendAsync("Runtime.evaluate", new JsonObject { ["expression"] = "1" }, StepLimit));
                _observed.WorkerEvents = worker.Events;
            }
        }
    }

    private DevToolsSession? AttachWorker(AudioProofDriver.Driving driving)
    {
        // The extension's service worker as a DevTools target: its Network events show the WebSocket handshake's Origin.
        DevToolsSession? worker = null;
        try
        {
            worker = driving.Await(DevToolsSession.AttachServiceWorkerAsync(driving.Port, driving.Clock, SpeechExtension.Origin, TimeSpan.FromSeconds(10), StepLimit));
            _observed.WorkerTarget = "attached: the service_worker target at " + SpeechExtension.Origin + "/";
            _observed.WorkerEvents = [];

            // Ownership passes to the caller, which disposes it.
            DevToolsSession attached = worker;
            worker = null;
            return attached;
        }
        catch (Exception error) when (error is InvalidOperationException or TimeoutException or System.Net.WebSockets.WebSocketException or HttpRequestException)
        {
            _observed.WorkerTarget = "not attached: " + error.Message;
            driving.Stage(_observed.WorkerTarget);
            return null;
        }
        finally
        {
            worker?.Dispose();
        }
    }

    private void Abandon(string directory, RecordingSpeechObserver observer, StubSpeechEngine engine, bool server)
    {
        // Watchdog thread: the run is stuck (CEF or a step did not return). Write what the bridge saw, then end the host.
        if (Interlocked.Exchange(ref _written, 1) != 0)
        {
            return;
        }

        string last;
        lock (_progress)
        {
            last = _progress.Count > 0 ? _progress[^1] : "(none)";
        }

        string failure = $"watchdog: the run did not finish within {Watchdog.TotalSeconds:F0} s; last stage: {last}";
        var facts = new JsonObject { ["server"] = ServiceLookup.Get<IEnvironment>().GetEnvironmentVariable("DENICE_AUDIO_SERVER"), ["extensionId"] = SpeechExtension.Id, ["counters"] = AudioProofLog.Installed().CounterReport };
        _ = TtsExtensionEvidence.Write(directory, TtsExtensionEvidence.Incomplete(observer, engine, failure, PlaybackConnects(server), Texts, Connection(observer)), facts);
        ServiceLookup.Get<IEnvironment>().FailFast(failure);
    }

    private void Stage(string directory, string text)
    {
        // Kept on disk at every stage, so a run that ends the test host still shows how far it got.
        _output.WriteLine(text);
        string log;
        lock (_progress)
        {
            _progress.Add(text);
            log = string.Join('\n', _progress);
        }

        ServiceLookup.Get<IFileWriter>().WriteAllText(Path.Combine(directory, "tts-progress.log"), log + "\n\n" + AudioProofLog.Installed().Events);
    }

    /// <summary>What the run observed about the extension's connection, filled in as the steps go.</summary>
    private sealed class Observed
    {
        internal string? FirstOrigin { get; set; }

        internal string? SecondOrigin { get; set; }

        internal IReadOnlyList<JsonNode> PageEvents { get; set; } = [];

        internal IReadOnlyList<JsonNode>? WorkerEvents { get; set; }

        internal string WorkerTarget { get; set; } = "not attempted";

        internal JsonNode? Storage { get; set; }
    }
}
