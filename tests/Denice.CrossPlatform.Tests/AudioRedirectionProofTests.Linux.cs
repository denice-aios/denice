// Copyright (c) Denice.ai. All rights reserved.

using System.Text.Json.Nodes;
using Denice.Abstractions.Contracts;
using Denice.CrossPlatform.Linux.Browser;
using Denice.CrossPlatform.Linux.Proof;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;
using Denice.TestHelpers;
using Xunit;
using Xunit.Abstractions;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The Linux browser-audio redirection proof (stage L1), compiled only with DeniceAudioRedirectionProof and run by
/// handoff/audio-proofs/linux/run-proof.sh in a container whose sinks are all null sinks. With a PulseAudio-compatible
/// server the mixer plays through DENICE's own libpulse stream and page speech comes from a private speech-dispatcher
/// playing to DENICE's speech sink; with no server (DENICE_AUDIO_SERVER=none) the mixer plays through DENICE's ALSA output and the
/// run measures Chromium's ALSA call sequence. Evidence goes to DENICE_AUDIO_PROOF_OUT.
/// </summary>
public sealed class AudioRedirectionProofTests
{
    private readonly IBrowserAudioRedirection _redirection = LinuxBrowserAudioRedirection.Create();
    private readonly SpeechBurstTracker _bursts = new(256);
    private readonly ITestOutputHelper _output;
    private readonly List<string> _progress = [];

    /// <summary>Initializes a new instance of the <see cref="AudioRedirectionProofTests"/> class.</summary>
    /// <param name="output">The evidence log.</param>
    public AudioRedirectionProofTests(ITestOutputHelper output)
    {
        _output = output;

        // The redirection reports its calls to the proof log from the browser's creation on.
        AudioProofLog.Install();
    }

    [Fact]
    [Trait("Category", "AudioRedirectionProof")]
    public void ChromiumAudioReachesOnlyTheMixer()
    {
        ISystemServices services = SystemServicesBuilder.Real().Build();
        TimeProvider clock = services.Clock;
        string directory = services.Environment.GetEnvironmentVariable("DENICE_AUDIO_PROOF_OUT") ?? Path.Combine(services.Environment.GetBaseDirectory(), "audio-proof");
        bool server = !string.Equals(services.Environment.GetEnvironmentVariable("DENICE_AUDIO_SERVER"), "none", StringComparison.Ordinal);
        int processId = services.Environment.GetProcessId();

        // The socket lives in a private temporary directory: the evidence directory may be a bind mount that cannot hold unix
        // sockets (measured in the Docker-on-macOS container).
        string socket = Path.Combine(services.FileSystem.GetDirectoryWriter().CreateTempSubdirectory("denice-speechd-"), "speechd.sock");

        // libc setenv first, before any audio library thread exists that could read the environment concurrently.
        if (server)
        {
            PulseSpeechCapture.UseSpeechAddress(socket);
        }

        // The product's output selection: DENICE's libpulse stream when a PulseAudio-compatible server answers, and with no
        // server an ALSA PCM on the default device (the plan's ALSA stage).
        using BrowserMixer audio = LinuxBrowserAudioMixer.Create();
        audio.Start(clock);
        MixerCore core = audio.Core;
        PulseSpeechCapture? speech = server ? PulseSpeechCapture.Start(processId, clock, audio.Core.Failures, new BurstObserver(_bursts)) : null;
        ITestProcess? daemon = null;
        var facts = new JsonObject { ["server"] = services.Environment.GetEnvironmentVariable("DENICE_AUDIO_SERVER"), ["output"] = audio.OutputName };
        AudioProofDriver.Evidence evidence;
        try
        {
            services.FileSystem.GetDirectoryWriter().CreateDirectory(directory);
            Stage(services, directory, "mixer output started: " + audio.OutputName);
            if (speech is not null)
            {
                daemon = StartSpeechDaemon(services, socket, speech.Sink, facts);
            }

            evidence = RunCases(services, directory, audio, speech, facts);
        }
        finally
        {
            audio.Dispose();
            speech?.Dispose();
            StopSpeechDaemon(daemon, facts);
            CopySpeechLogs(services, socket, directory);
        }

        facts["redirectedStreamsOpenAfterShutdown"] = _redirection.OpenStreams;
        facts["alsaSequences"] = AudioProofLog.Shared.HandleReport;
        Verify(services, directory, evidence, core, facts, server);
    }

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
            _ = core.Register(speech);
        }
    }

    private static ITestProcess StartSpeechDaemon(ISystemServices services, string socket, string sink, JsonObject facts)
    {
        // Everything the daemon writes stays on the container's own filesystem: its line-by-line logging to the evidence
        // bind mount delayed its socket by about 50 seconds (measured). Its logs are copied to the evidence afterwards.
        string root = Path.GetDirectoryName(socket)!;
        string config = Path.Combine(root, "config");
        services.FileSystem.GetDirectoryWriter().CreateDirectory(Path.Combine(config, "modules"));
        services.FileSystem.GetDirectoryWriter().CreateDirectory(Path.Combine(root, "logs"));
        string settings = $"""
            AudioOutputMethod "pulse"
            AudioPulseDevice "{sink}"
            AddModule "espeak-ng" "sd_espeak-ng" "espeak-ng.conf"
            DefaultModule espeak-ng
            LogLevel 3
            """;
        services.FileSystem.GetFileWriter().WriteAllText(Path.Combine(config, "speechd.conf"), settings);
        const string module = "/etc/speech-dispatcher/modules/espeak-ng.conf";
        if (services.FileSystem.GetFileReader().Exists(module))
        {
            services.FileSystem.GetFileWriter().WriteAllText(Path.Combine(config, "modules", "espeak-ng.conf"), services.FileSystem.GetFileReader().ReadAllText(module));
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
        long started = services.Clock.GetTimestamp();
        bool present = false;
        while (!present && services.Clock.GetElapsedTime(started) < TimeSpan.FromSeconds(60))
        {
            present = Accepts(socket);
            Task.Delay(TimeSpan.FromMilliseconds(100), services.Clock).GetAwaiter().GetResult();
        }

        facts["speechSocketPresent"] = present;
        facts["speechSocketAfterMs"] = services.Clock.GetElapsedTime(started).TotalMilliseconds;
        facts["speechDaemonPid"] = services.FileSystem.GetFileReader().Exists(pidFile) ? services.FileSystem.GetFileReader().ReadAllText(pidFile).Trim() : string.Empty;
        return daemon;
    }

    private static void CopySpeechLogs(ISystemServices services, string socket, string directory)
    {
        string logs = Path.Combine(Path.GetDirectoryName(socket)!, "logs");
        if (!services.FileSystem.GetDirectoryReader().DirectoryExists(logs))
        {
            return;
        }

        string target = Path.Combine(directory, "speechd-logs");
        services.FileSystem.GetDirectoryWriter().CreateDirectory(target);
        foreach (string log in services.FileSystem.GetDirectoryReader().EnumerateFiles(logs, "*.log", new EnumerationOptions()))
        {
            services.FileSystem.GetFileWriter().WriteAllText(Path.Combine(target, Path.GetFileName(log)), services.FileSystem.GetFileReader().ReadAllText(log));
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

    private AudioProofDriver.Evidence RunCases(ISystemServices services, string directory, BrowserMixer audio, PulseSpeechCapture? speech, JsonObject facts)
    {
        MixerCore core = audio.Core;

        // DENICE_AUDIO_PROOF_BASELINE=1 runs the same cases with the normal, unredirected browser (null sinks only), to
        // separate CEF's own behaviour in the container from the redirection's.
        bool baseline = string.Equals(services.Environment.GetEnvironmentVariable("DENICE_AUDIO_PROOF_BASELINE"), "1", StringComparison.Ordinal);
        facts["baseline"] = baseline;
        var host = new ProofChromiumHost(LinuxChromiumHost.CreateHost(), NoPageSpeech.Instance);
        IPlatformBrowser browser = baseline ? LinuxChromiumHost.CreateBrowser(host) : LinuxChromiumHost.CreateBrowser(host, audio, NoPageSpeech.Instance, _redirection);
        AudioProofDriver.Evidence evidence = AudioProofDriver.Run(services, browser, core, Path.Combine(directory, "cache"), "denice_explicit", text => Stage(services, directory, text), () => Register(core, speech));
        if (speech is not null)
        {
            facts["speechCapturedFrames"] = speech.FramesCaptured;
            facts["speechSoundingFrames"] = speech.SoundingFrames;
            facts["speechTrimmedFrames"] = speech.TrimmedFrames;
            facts["speechFramesMixed"] = speech.FramesMixed;
            facts["speechSink"] = speech.Sink;
            facts["speechBursts"] = SpeechBursts(_bursts, evidence.PageOffsetMilliseconds);
            core.Unregister(speech);
        }

        return evidence;
    }

    private void Verify(ISystemServices services, string directory, AudioProofDriver.Evidence evidence, MixerCore core, JsonObject facts, bool server)
    {
        // Chromium writes 16-bit samples on its ALSA path (measured), so the no-server pass checks the exactly quantized ramp.
        RampAnalysis.Precision precision = server ? RampAnalysis.Precision.Float : RampAnalysis.Precision.Signed16;
        JsonObject report = AudioProofReport.Write(services, directory, evidence, core, facts, AudioProofReport.MediaReference(services, false), precision);
        _output.WriteLine(report.ToJsonString());
        Assert.True(evidence.Results.ContainsKey("final"), "The case table must run to its final ramp.");
        Assert.All(report["cases"]!.AsArray(), item => Assert.True((bool)item!["accept"]!, item.ToJsonString()));
        Assert.Null(core.Failure);
        if (server)
        {
            Assert.Equal(0, AudioProofLog.Shared.Counter("real playback connects"));
            Assert.True(AudioProofLog.Shared.Counter("redirected playback connects") > 0, "Chromium's playback streams must be redirected.");
        }
        else
        {
            Assert.True(AudioProofLog.Shared.Counter("redirected ALSA playback opens") > 0, "Chromium's ALSA playback must be redirected.");
        }
    }

    private void Stage(ISystemServices services, string directory, string text)
    {
        // Kept on disk at every stage, so a run that ends the test host still shows how far it got.
        _output.WriteLine(text);
        _progress.Add(text);
        services.FileSystem.GetFileWriter().WriteAllText(Path.Combine(directory, "progress.log"), string.Join('\n', _progress) + "\n\n" + AudioProofLog.Shared.Events);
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
