// Copyright (c) Denice.ai. All rights reserved.

using System.Text.Json.Nodes;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;
using Denice.Desktop.Native;
using Denice.TestHelpers;
using Xilium.CefGlue;
using Xunit;
using static Denice.CrossPlatform.Tests.MixerHarness;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The Windows media-element reference pass (part of the W1 proof), run only when selected by category (Category=Proof). Chromium
/// fades a media element's first 240 samples in before any OS stream, so the redirected pass's media row needs an
/// unredirected reference, as the Linux baseline gives. Here no redirection is installed; CEF's own audio capture records
/// Chromium's audio-service output after the fade (hosted runners have no endpoint, and the capture runs on its own
/// timer). CEF starts that capture only once the page is audible, so the case plays its background tone and a WebAudio
/// ramp for over a second before the element. CEF mutes what it captures and initializes once per process, so this pass
/// has its own category and runs in its own test process (eng/audio-proof/windows/run-proof.ps1), before the redirected
/// pass; its capture goes to DENICE_AUDIO_PROOF_OUT/reference/media-reference.f32. The capture is a decorator of the
/// registered Windows Chromium host (<see cref="ReferenceCaptureHost"/>) that adds CEF's own audio handler.
/// </summary>
public sealed partial class AudioRedirectionProofTests
{
    private static readonly string[] ReferenceCases = ["concurrent"];

    [Fact]
    [Trait("Category", "AudioRedirectionReference")]
    [Trait("Category", "Proof")]
    public void CefCaptureHoldsTheMediaElementFromItsFirstSample()
    {
        // The browser's own audio handler captures what Chromium plays; the redirection is not installed. The pass runs
        // alone in its test process, so its layer is the whole process's: CEF's capture threads see it. Its home is in the
        // pass's output folder (BeginPass).
        string directory = ProofOutput("reference");

        // CEF calls its audio handler on its own threads, which see only this process-wide layer, so the evidence log is the
        // audio sink here rather than on the driver's run layer.
        var evidence = new AudioProofDriver.Evidence();
        using var output = new FakeMixerOutput();
        using TestLayer t = BeginPass(directory)
            .Use<IBrowserAudioRedirection>(new NoRedirection())
            .Use<IMixerOutput>(output)
            .Use(LoggingSink.Create(evidence.Log))
            .Wrap<IChromiumHost>(host => new ReferenceCaptureHost(host));
        AudioProofLog.Install(t);
        ServiceLookup.Get<IDirectoryWriter>().CreateDirectory(directory);

        // The browser starts only on a started mixer, so the mixer runs on the timer-driven fake output. No source registers
        // with it: the reference pass redirects nothing; the driver reads only its speech count.
        MixerCore core = ServiceLookup.Get<MixerCore>();
        using (BrowserMixer audio = ServiceLookup.Get<BrowserMixer>())
        {
            audio.Start(ServiceLookup.Get<TimeProvider>());
            IPlatformBrowser browser = ServiceLookup.Get<IPlatformBrowser>();
            _ = AudioProofDriver.Run(browser, core, string.Empty, text => Stage(directory, text), only: ReferenceCases, evidence: evidence);
        }

        string errors = AudioProofScore.ClassifyCaptureErrors(evidence.Log.ErrorAfterCloseRequest, evidence.Log.PacketsAtError, evidence.Log.PacketsAtCloseRequest, evidence.Log.Packets.Count);
        string[] gaps = AudioProofScore.FindCaptureGaps(evidence.Log.PacketTimes, [.. evidence.Log.Packets.Select(packet => packet.Length)], evidence.Log.Format.Rate);
        var facts = new JsonObject
        {
            ["capture"] = "CefAudioHandler",
            ["redirection"] = "not installed",
            ["captureErrors"] = errors,
            ["captureGaps"] = new JsonArray([.. gaps.Select(gap => JsonValue.Create(gap))]),
        };
        JsonObject report = AudioProofReport.WriteReference(directory, evidence, facts);
        _output.WriteLine(report.ToJsonString());
        Assert.True(evidence.Results.ContainsKey("concurrent"), "The media-element case must run.");
        Assert.Equal(0, AudioProofLog.Installed().Counter("DENICE IAudioClient activations"));
        Assert.True(evidence.Log.Packets.Count > 0, "CEF's capture must hold the media element's audio.");
        Assert.Equal(new MixerHarness.AudioFormat(2, MixerCore.SampleRate), evidence.Log.Format);
        Assert.True(errors is AudioProofScore.NoCaptureError or AudioProofScore.TeardownAfterCompleteCapture, $"{errors}: {string.Join("; ", evidence.Log.Errors)}");

        // Completeness and gaps are recorded as evidence: CEF's loopback resamples every source (snooper_node.cc), so its
        // capture is not bit-exact, and a gap is Chromium's own playback dropping audio with no redirection installed (issue
        // #245), never a redirection problem; the media row is judged against Chromium's fade model in the redirected pass.
        _output.WriteLine("reference complete: " + report["reference"]!.ToJsonString());
        _output.WriteLine("reference capture gaps: " + (gaps.Length == 0 ? "none" : string.Join("; ", gaps)));
    }

    /// <summary>The reference pass installs no redirection: Chromium plays to CEF's own audio capture.</summary>
    private sealed class NoRedirection : IBrowserAudioRedirection
    {
        public int OpenStreams => 0;

        public void Install(IMixer core, TimeProvider clock)
        {
            // The reference capture redirects nothing.
        }
    }

    /// <summary>
    /// The reference capture: a decorator of the Windows CEF host that adds CEF's own audio handler, so the browser's audio
    /// reaches the sink unredirected (the reference the redirected path is compared with). Everything else is the Windows
    /// host's.
    /// </summary>
    /// <param name="inner">The Windows host.</param>
    private sealed class ReferenceCaptureHost(IChromiumHost inner) : IChromiumHost
    {
        public string BrowserHelper => inner.BrowserHelper;

        /// <inheritdoc />
        public void ConfigureSettings(CefSettings settings) => inner.ConfigureSettings(settings);

        public void ConfigureCommandLine(CefCommandLine commandLine) => inner.ConfigureCommandLine(commandLine);

        public void ForwardFrame(IPlatformBrowserFrameSink sink, CefPaintElementType type, CefAcceleratedPaintInfo info) => inner.ForwardFrame(sink, type, info);

        public CefAudioHandler? CreateAudioHandler(IPlatformBrowserAudioSink sink) => ServiceLookup.Get<ICefRuntimeLoader>().CreateAudioHandler(new ReferenceAudio(sink));
    }

    /// <summary>
    /// The browser's audio as CEF's own capture gives it: the CEF library's owner copies each borrowed packet planar, and this
    /// hands it to the browser's audio sink.
    /// </summary>
    /// <param name="sink">The browser's audio sink.</param>
    private sealed class ReferenceAudio(IPlatformBrowserAudioSink sink) : ICefAudioTarget
    {
        public bool TryChooseFormat(out CefChannelLayout channelLayout, out int sampleRate)
        {
            // CEF's default is 44.1 kHz; the mixer and the proof's ramps are 48 kHz.
            channelLayout = CefChannelLayout.Stereo;
            sampleRate = MixerCore.SampleRate;
            return true;
        }

        public void OnStarted(int channels, int sampleRate) => sink.OnAudioStarted(channels, sampleRate);

        public void OnPacket(ReadOnlySpan<float> planar, int frames, long pts) => sink.OnAudioPacket(planar, frames, pts);

        public void OnStopped() => sink.OnAudioStopped();

        public void OnError(string message) => sink.OnAudioError(message);
    }
}
