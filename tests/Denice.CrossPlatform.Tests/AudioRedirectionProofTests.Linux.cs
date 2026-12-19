// Copyright (c) Denice.ai. All rights reserved.

using System.Text.Json.Nodes;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.Linux.Browser;
using Denice.CrossPlatform.Linux.Proof;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;
using Denice.TestHelpers;
using Xunit;
using Xunit.Abstractions;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The Linux browser-audio redirection proof (stage L1), run only when selected by category (Category=Proof) and run by
/// handoff/audio-proofs/linux/run-proof.sh in a container whose sinks are all null sinks. With a PulseAudio-compatible
/// server the mixer plays through DENICE's own libpulse stream and page speech comes from a private speech-dispatcher
/// playing to DENICE's speech sink; with no server (DENICE_AUDIO_SERVER=none) the mixer plays through DENICE's ALSA output and the
/// run measures Chromium's ALSA call sequence. Evidence goes to DENICE_AUDIO_PROOF_OUT.
/// </summary>
public sealed class AudioRedirectionProofTests
{
    private readonly SpeechBurstTracker _bursts = new(256);
    private readonly ITestOutputHelper _output;
    private readonly List<string> _progress = [];

    /// <summary>Initializes a new instance of the <see cref="AudioRedirectionProofTests"/> class.</summary>
    /// <param name="output">The evidence log.</param>
    public AudioRedirectionProofTests(ITestOutputHelper output) => _output = output;

    [Fact]
    [Trait("Category", "AudioRedirectionProof")]
    [Trait("Category", "Proof")]
    public void ChromiumAudioReachesOnlyTheMixer()
    {
        // The whole process's layer: PulseAudio and ALSA callbacks and Chromium's audio threads see what the run puts on it.
        using TestLayer t = TestLookup.BeginForProcess(Unfaked.Production);

        // DENICE_AUDIO_PROOF_BASELINE=1 runs the same cases with the normal, unredirected browser (null sinks only), to
        // separate CEF's own behaviour in the container from the redirection's.
        bool baseline = string.Equals(ServiceLookup.Get<IEnvironment>().GetEnvironmentVariable("DENICE_AUDIO_PROOF_BASELINE"), "1", StringComparison.Ordinal);

        UseProofServices(t, baseline);
        TimeProvider clock = ServiceLookup.Get<TimeProvider>();
        string directory = ServiceLookup.Get<IEnvironment>().GetEnvironmentVariable("DENICE_AUDIO_PROOF_OUT") ?? Path.Combine(ServiceLookup.Get<IEnvironment>().GetBaseDirectory(), "audio-proof");
        bool server = !string.Equals(ServiceLookup.Get<IEnvironment>().GetEnvironmentVariable("DENICE_AUDIO_SERVER"), "none", StringComparison.Ordinal);
        int processId = ServiceLookup.Get<IEnvironment>().GetProcessId();

        // The socket lives in a private temporary directory: the evidence directory may be a bind mount that cannot hold unix
        // sockets (measured in the Docker-on-macOS container).
        string socket = Path.Combine(ServiceLookup.Get<IDirectoryWriter>().CreateTempSubdirectory("denice-speechd-"), "speechd.sock");

        // libc setenv first, before any audio library thread exists that could read the environment concurrently.
        if (server)
        {
            PulseSpeechCapture.UseSpeechAddress(socket);
        }

        // The product's output selection: DENICE's libpulse stream when a PulseAudio-compatible server answers, and with no
        // server an ALSA PCM on the default device (the plan's ALSA stage).
        BrowserMixer audio = ServiceLookup.Get<BrowserMixer>();
        audio.Start(clock);
        MixerCore core = ServiceLookup.Get<MixerCore>();
        PulseSpeechCapture? speech = server ? ServiceLookup.Get<PulseSpeechCapture>() : null;
        speech?.Start(processId);
        ITestProcess? daemon = null;
        string output = MixerOutputNote();
        var facts = new JsonObject { ["server"] = ServiceLookup.Get<IEnvironment>().GetEnvironmentVariable("DENICE_AUDIO_SERVER"), ["output"] = output, ["baseline"] = baseline };
        AudioProofDriver.Evidence evidence;
        try
        {
            ServiceLookup.Get<IDirectoryWriter>().CreateDirectory(directory);
            Stage(directory, "mixer output started: " + output);
            if (speech is not null)
            {
                daemon = StartSpeechDaemon(socket, speech.Sink, facts);
            }

            evidence = RunCases(directory, speech, facts);
        }
        finally
        {
            audio.Dispose();
            speech?.Dispose();
            StopSpeechDaemon(daemon, facts);
            CopySpeechLogs(socket, directory);
        }

        facts["redirectedStreamsOpenAfterShutdown"] = ServiceLookup.Get<IBrowserAudioRedirection>().OpenStreams;
        facts["alsaSequences"] = AudioProofLog.Installed().HandleReport;
        Verify(directory, evidence, core, facts, server);
    }

    /// <summary>
    /// Fakes, on a Linux proof's layer, the redirected browser the proof runs: the proof log as the redirection's trace
    /// probe, and a fresh mixer core, mixer, mixer output, PulseAudio and ALSA redirections and browser for this run, on the
    /// product's Linux host with the proof's CEF switches (<see cref="ProofChromiumHost"/>). A baseline run installs no
    /// redirection.
    /// </summary>
    /// <param name="t">The proof's layer.</param>
    /// <param name="redirected">Whether Chromium's audio is redirected into the mixer.</param>
    internal static void UseRedirectedBrowser(TestLayer t, bool redirected)
    {
        AudioProofLog.Install(t);
        t.Shared(_ => new MixerCore());
        t.Shared(_ => new BrowserMixer());
        t.Shared<IMixerOutput>(_ => new LinuxMixerOutput());
        t.Shared<IPulseRedirection>(_ => new PulseRedirection());
        t.Shared<IAlsaRedirection>(_ => new AlsaRedirection());

        // The baseline installs no redirection, so Chromium's audio stays with the real libraries.
        t.Shared<IBrowserAudioRedirection>(_ => redirected ? new LinuxBrowserAudioRedirection() : new FakeAudioRedirection([]));
        t.Wrap<IChromiumHost>(real => new ProofChromiumHost(real));
        t.Shared<IPlatformBrowser>(_ => new CefPlatformBrowser());
    }

    /// <summary>Gets the mixer output DENICE started, as it notes it in the proof log: libpulse on the server, or ALSA.</summary>
    /// <returns>The note, or empty when none was made.</returns>
    internal static string MixerOutputNote() =>
        AudioProofLog.Installed().Events.Split('\n').LastOrDefault(line => line.Contains("DENICE mixer output: ", StringComparison.Ordinal))?.Trim() ?? string.Empty;

    private static JsonArray SpeechBursts(SpeechBurstTracker tracker, double hostMinusPageMs)
    {
        // Host milliseconds on the clock the mixer stamps packets with; page milliseconds = host - pageClock.hostMinusPageMs.
        var bursts = new JsonArray();
        foreach (SpeechBurstTracker.Burst burst in tracker.Bursts)
        {
            double captured = burst.CapturedHostNanoseconds / 1e6;
            bool mixed = burst.MixedHostNanoseconds >= 0;
            bursts.Add(new JsonObject
            {
                ["frame"] = burst.Frame,
                ["capturedHostMs"] = captured,
                ["capturedPageMs"] = captured - hostMinusPageMs,
                ["pendingFramesAtCapture"] = burst.PendingFrames,
                ["overflowFramesAtCapture"] = burst.OverflowFrames,
                ["firstMixedHostMs"] = mixed ? burst.MixedHostNanoseconds / 1e6 : null,
                ["firstMixedPageMs"] = mixed ? (burst.MixedHostNanoseconds / 1e6) - hostMinusPageMs : null,
            });
        }

        return bursts;
    }

    private static void Register(MixerCore core, PulseSpeechCapture? speech)
    {
        // The speech monitor is always sounding (silence included), so it joins the mix only once the browser drains it.
        if (speech is not null)
        {
            speech.Arm();
            _ = core.Register(speech.MixerHandle);
        }
    }

    private static ITestProcess StartSpeechDaemon(string socket, string sink, JsonObject facts)
    {
        // Everything the daemon writes stays on the container's own filesystem: its line-by-line logging to the evidence
        // bind mount delayed its socket by about 50 seconds (measured). Its logs are copied to the evidence afterwards.
        string root = Path.GetDirectoryName(socket)!;
        string config = Path.Combine(root, "config");
        ServiceLookup.Get<IDirectoryWriter>().CreateDirectory(Path.Combine(config, "modules"));
        ServiceLookup.Get<IDirectoryWriter>().CreateDirectory(Path.Combine(root, "logs"));
        string settings = $"""
            AudioOutputMethod "pulse"
            AudioPulseDevice "{sink}"
            AddModule "espeak-ng" "sd_espeak-ng" "espeak-ng.conf"
            DefaultModule espeak-ng
            LogLevel 3
            """;
        ServiceLookup.Get<IFileWriter>().WriteAllText(Path.Combine(config, "speechd.conf"), settings);
        const string module = "/etc/speech-dispatcher/modules/espeak-ng.conf";
        if (ServiceLookup.Get<IFileReader>().Exists(module))
        {
            ServiceLookup.Get<IFileWriter>().WriteAllText(Path.Combine(config, "modules", "espeak-ng.conf"), ServiceLookup.Get<IFileReader>().ReadAllText(module));
        }

        string pidFile = Path.Combine(root, "speechd.pid");

        // The daemon keeps the launcher's output, so it is sent to its own log rather than the test's.
        string[] arguments =
        [
            "-c",
            "exec speech-dispatcher -d -c unix_socket -S \"$1\" -C \"$2\" -P \"$3\" -t 0 -L \"$4\" >\"$4/stdout.log\" 2>&1",
            "sh",
            socket,
            config,
            pidFile,
            Path.Combine(root, "logs"),
        ];

        // speech-dispatcher 0.12 stays in the foreground with -d; exec makes this process the daemon itself.
        ITestProcess daemon = TestProcess.Start(new TestProcessStart("sh", arguments, [], RedirectInput: false, RedirectOutput: false, RedirectError: false));

        // The daemon creates its socket only after its module has listed every voice; libspeechd connects once, when
        // Chromium's speech starts up, so the browser starts only after the socket exists.
        long started = ServiceLookup.Get<TimeProvider>().GetTimestamp();
        bool present = false;
        while (!present && ServiceLookup.Get<TimeProvider>().GetElapsedTime(started) < TimeSpan.FromSeconds(60))
        {
            present = Accepts(socket);
            Task.Delay(TimeSpan.FromMilliseconds(100), ServiceLookup.Get<TimeProvider>()).GetAwaiter().GetResult();
        }

        facts["speechSocketPresent"] = present;
        facts["speechSocketAfterMs"] = ServiceLookup.Get<TimeProvider>().GetElapsedTime(started).TotalMilliseconds;
        facts["speechDaemonPid"] = ServiceLookup.Get<IFileReader>().Exists(pidFile) ? ServiceLookup.Get<IFileReader>().ReadAllText(pidFile).Trim() : string.Empty;
        return daemon;
    }

    private static void CopySpeechLogs(string socket, string directory)
    {
        string logs = Path.Combine(Path.GetDirectoryName(socket)!, "logs");
        if (!ServiceLookup.Get<IDirectoryEnumerator>().DirectoryExists(logs))
        {
            return;
        }

        string target = Path.Combine(directory, "speechd-logs");
        ServiceLookup.Get<IDirectoryWriter>().CreateDirectory(target);
        foreach (string log in ServiceLookup.Get<IDirectoryEnumerator>().EnumerateFiles(logs, "*.log", new EnumerationOptions()))
        {
            ServiceLookup.Get<IFileWriter>().WriteAllText(Path.Combine(target, Path.GetFileName(log)), ServiceLookup.Get<IFileReader>().ReadAllText(log));
        }
    }

    private static bool Accepts(string socket)
    {
        using var probe = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.Unix, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Unspecified);
        try
        {
            probe.Connect(new System.Net.Sockets.UnixDomainSocketEndPoint(socket));
            return true;
        }
        catch (System.Net.Sockets.SocketException)
        {
            return false;
        }
    }

    private static void StopSpeechDaemon(ITestProcess? daemon, JsonObject facts)
    {
        if (daemon is null)
        {
            return;
        }

        using (daemon)
        {
            facts["speechDaemonRunningAtEnd"] = !daemon.HasExited;
            if (!daemon.HasExited)
            {
                daemon.Kill(entireTree: false);
            }
        }
    }

    private AudioProofDriver.Evidence RunCases(string directory, PulseSpeechCapture? speech, JsonObject facts)
    {
        MixerCore core = ServiceLookup.Get<MixerCore>();
        IPlatformBrowser browser = ServiceLookup.Get<IPlatformBrowser>();
        AudioProofDriver.Evidence evidence = AudioProofDriver.Run(browser, core, ProofChromiumHost.ExplicitDevice, text => Stage(directory, text), () => Register(core, speech));
        if (speech is not null)
        {
            facts["speechCapturedFrames"] = speech.FramesCaptured;
            facts["speechSoundingFrames"] = speech.SoundingFrames;
            facts["speechTrimmedFrames"] = speech.TrimmedFrames;
            facts["speechFramesMixed"] = speech.FramesMixed;
            facts["speechSink"] = speech.Sink;
            facts["speechBursts"] = SpeechBursts(_bursts, evidence.PageOffsetMilliseconds);
            core.Unregister(speech.MixerHandle);
        }

        return evidence;
    }

    private void Verify(string directory, AudioProofDriver.Evidence evidence, MixerCore core, JsonObject facts, bool server)
    {
        // Chromium writes 16-bit samples on its ALSA path (measured), so the no-server pass checks the exactly quantized ramp.
        RampAnalysis.Precision precision = server ? RampAnalysis.Precision.Float : RampAnalysis.Precision.Signed16;
        JsonObject report = AudioProofReport.Write(directory, evidence, core, facts, AudioProofReport.MediaReference(false), precision);
        _output.WriteLine(report.ToJsonString());
        Assert.True(evidence.Results.ContainsKey("final"), "The case table must run to its final ramp.");
        Assert.All(report["cases"]!.AsArray(), item => Assert.True((bool)item!["accept"]!, item.ToJsonString()));
        Assert.Null(core.Failure);
        if (server)
        {
            Assert.Equal(0, AudioProofLog.Installed().Counter("real playback connects"));
            Assert.True(AudioProofLog.Installed().Counter("redirected playback connects") > 0, "Chromium's playback streams must be redirected.");
        }
        else
        {
            Assert.True(AudioProofLog.Installed().Counter("redirected ALSA playback opens") > 0, "Chromium's ALSA playback must be redirected.");
        }
    }

    /// <summary>
    /// Puts the Linux proof's own registrations (its page speech capture) beside the Linux platform services, the capture's
    /// burst observer, the redirected (or, for the baseline, unredirected) browser, and no page speech on the run's layer.
    /// </summary>
    private void UseProofServices(TestLayer t, bool baseline)
    {
        t.Register(Denice.CrossPlatform.Linux.Proof.Registration.Register);
        t.Use<ISpeechCaptureObserver>(new BurstObserver(_bursts));
        UseRedirectedBrowser(t, redirected: !baseline);
        t.Shared<IPageSpeech>(l => l.Get<NoPageSpeech>());
    }

    private void Stage(string directory, string text)
    {
        // Kept on disk at every stage, so a run that ends the test host still shows how far it got.
        _output.WriteLine(text);
        _progress.Add(text);
        ServiceLookup.Get<IFileWriter>().WriteAllText(Path.Combine(directory, "progress.log"), string.Join('\n', _progress) + "\n\n" + AudioProofLog.Installed().Events);
    }

    /// <summary>The speech capture's burst timing, kept by the proof's tracker.</summary>
    /// <param name="tracker">The tracker.</param>
    private sealed class BurstObserver(SpeechBurstTracker tracker) : ISpeechCaptureObserver
    {
        /// <inheritdoc />
        public void OnCaptured(ReadOnlySpan<float> samples, long queuedFrom, long pendingBefore, long overflows, long hostNanoseconds) =>
            tracker.OnCaptured(samples, queuedFrom, pendingBefore, overflows, hostNanoseconds);

        /// <inheritdoc />
        public void OnMixed(long mixedFrames, long hostNanoseconds) => tracker.OnMixed(mixedFrames, hostNanoseconds);
    }
}
