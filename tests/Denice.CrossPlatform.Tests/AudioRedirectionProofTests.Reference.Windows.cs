// Copyright (c) Denice.ai. All rights reserved.

using System.Text.Json.Nodes;
using Denice.Abstractions.Contracts;
using Denice.CrossPlatform.Browser;
using Denice.CrossPlatform.Windows.Browser;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;
using Denice.TestHelpers;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The Windows media-element reference pass (part of the W1 proof), compiled only with DeniceAudioRedirectionProof. Chromium
/// fades a media element's first 240 samples in before any OS stream, so the redirected pass's media row needs an
/// unredirected reference, as the Linux baseline gives. Here no redirection is installed; CEF's own audio capture records
/// Chromium's audio-service output after the fade (hosted runners have no endpoint, and the capture runs on its own
/// timer). CEF starts that capture only once the page is audible, so the case plays its background tone and a WebAudio
/// ramp for over a second before the element. CEF mutes what it captures and initializes once per process, so this pass
/// has its own category and runs in its own test process (eng/audio-proof/windows/run-proof.ps1), before the redirected
/// pass; its capture goes to DENICE_AUDIO_PROOF_OUT/reference/media-reference.f32.
/// </summary>
public sealed partial class AudioRedirectionProofTests
{
    private static readonly string[] ReferenceCases = ["concurrent"];

    [Fact]
    [Trait("Category", "AudioRedirectionReference")]
    public void CefCaptureHoldsTheMediaElementFromItsFirstSample()
    {
        ISystemServices services = SystemServicesBuilder.Real().Build();
        string root = services.Environment.GetEnvironmentVariable("DENICE_AUDIO_PROOF_OUT") ?? Path.Combine(services.Environment.GetBaseDirectory(), "audio-proof");
        string directory = Path.Combine(root, "reference");
        services.FileSystem.GetDirectoryWriter().CreateDirectory(directory);

        // No source registers with this mixer: the reference pass redirects nothing; the driver reads only its speech count.
        var core = new MixerCore();
        IPlatformBrowser browser = WindowsChromiumHost.CreateBrowserWithAudioReference();
        AudioProofDriver.Evidence evidence = AudioProofDriver.Run(services, browser, core, Path.Combine(directory, "cache"), string.Empty, text => Stage(services, directory, text), only: ReferenceCases);

        string errors = AudioProofScore.ClassifyCaptureErrors(evidence.Log.ErrorAfterCloseRequest, evidence.Log.PacketsAtError, evidence.Log.PacketsAtCloseRequest, evidence.Log.PacketTimes, [.. evidence.Log.Packets.Select(packet => packet.Length)], evidence.Log.Format.Rate);
        var facts = new JsonObject { ["capture"] = "CefAudioHandler", ["redirection"] = "not installed", ["captureErrors"] = errors };
        JsonObject report = AudioProofReport.WriteReference(services, directory, evidence, facts);
        _output.WriteLine(report.ToJsonString());
        Assert.True(evidence.Results.ContainsKey("concurrent"), "The media-element case must run.");
        Assert.Equal(0, AudioProofLog.Shared.Counter("DENICE IAudioClient activations"));
        Assert.Equal(new MixerHarness.AudioFormat(2, MixerCore.SampleRate), evidence.Log.Format);
        Assert.True(errors is AudioProofScore.NoCaptureError or AudioProofScore.TeardownAfterCompleteCapture, $"{errors}: {string.Join("; ", evidence.Log.Errors)}");

        // Completeness is recorded as evidence: CEF's loopback resamples every source (snooper_node.cc), so its capture is
        // not bit-exact; the media row is judged against Chromium's fade model in the redirected pass.
        _output.WriteLine("reference complete: " + report["reference"]!.ToJsonString());
    }
}
