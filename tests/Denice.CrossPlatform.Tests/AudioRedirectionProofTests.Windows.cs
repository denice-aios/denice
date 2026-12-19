// Copyright (c) Denice.ai. All rights reserved.

using System.Text.Json.Nodes;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;
using Denice.TestHelpers;
using Xunit;
using Xunit.Abstractions;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The Windows browser-audio redirection proof (stage W1), run only when selected by category (Category=Proof). Hosted runners
/// have no audio endpoint, so the mixer runs on the test-only timer-driven <see cref="FakeMixerOutput"/> and the
/// redirected enumerator supplies one virtual default endpoint; nothing reaches any device. Evidence goes to
/// DENICE_AUDIO_PROOF_OUT. The explicit-device case selects the first audio output that is not "default" or
/// "communications" (or the one whose label contains DENICE_AUDIO_EXPLICIT_LABEL). The media-element row is judged against
/// the reference pass's capture named by DENICE_AUDIO_PROOF_MEDIA_REFERENCE, only when that capture is complete.
/// </summary>
public sealed partial class AudioRedirectionProofTests
{
    private readonly ITestOutputHelper _output;
    private readonly List<string> _progress = [];

    /// <summary>Initializes a new instance of the <see cref="AudioRedirectionProofTests"/> class.</summary>
    /// <param name="output">The evidence log.</param>
    public AudioRedirectionProofTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    [Trait("Category", "AudioRedirectionProof")]
    [Trait("Category", "Proof")]
    public void ChromiumAudioReachesOnlyTheMixer()
    {
        // The redirection reports its calls to the proof log from the browser's creation on, the proof (virtual endpoint,
        // activation diagnostics, client history) is its probe, and the mixer runs on the timer-driven fake output.
        // The proof runs alone in its test process: its layer is the whole process's, so Chromium's WASAPI and COM calls on
        // native threads see the proof's probe and the fake output. Its home is in the proof's output folder (BeginPass).
        string directory = ProofOutput(pass: null);
        using TestLayer t = BeginPass(directory);
        using var output = new FakeMixerOutput();
        t.Register(Denice.CrossPlatform.Windows.Proof.Registration.Register).Use<IMixerOutput>(output);
        AudioProofLog.Install(t);
        TimeProvider clock = ServiceLookup.Get<TimeProvider>();
        string label = ServiceLookup.Get<IEnvironment>().GetEnvironmentVariable("DENICE_AUDIO_EXPLICIT_LABEL") ?? string.Empty;
        ServiceLookup.Get<IDirectoryWriter>().CreateDirectory(directory);
        var facts = new JsonObject { ["output"] = nameof(FakeMixerOutput), ["explicitLabel"] = label };
        AudioProofDriver.Evidence evidence;
        MixerCore core = ServiceLookup.Get<MixerCore>();
        using (BrowserMixer audio = ServiceLookup.Get<BrowserMixer>())
        {
            audio.Start(clock);
            IPlatformBrowser browser = ServiceLookup.Get<IPlatformBrowser>();
            evidence = AudioProofDriver.Run(browser, core, label, text => Stage(directory, text));
        }

        facts["fakeOutputCycles"] = output.Cycles;
        facts["fakeOutputWakes"] = output.Wakes;
        facts["fakeOutputLateWakes"] = output.LateWakes;
        facts["fakeOutputSkippedCycles"] = output.SkippedCycles;
        JsonObject report = AudioProofReport.Write(directory, evidence, core, facts, AudioProofReport.MediaReference(true), RampAnalysis.Precision.Float);
        _output.WriteLine(report.ToJsonString());
        Assert.True(evidence.Results.ContainsKey("final"), "The case table must run to its final ramp.");
        Assert.True(AudioProofLog.Installed().Counter("DENICE IAudioClient activations") > 0, "Chromium's WASAPI streams must be redirected.");
        Assert.Equal(0, AudioProofLog.Installed().Counter("waveOutOpen (redirected)"));
        Assert.All(report["cases"]!.AsArray(), item => Assert.True((bool)item!["accept"]!, item.ToJsonString()));
        Assert.Null(core.Failure);
    }

    /// <summary>
    /// Gets a proof pass's output folder: DENICE_AUDIO_PROOF_OUT (or audio-proof beside the tests), or the named pass's
    /// folder in it. It is read on a layer of its own, before the pass's process-wide layer (<see cref="BeginPass"/>) begins.
    /// </summary>
    /// <param name="pass">The pass's folder in the proof's output folder, or null for the output folder itself.</param>
    /// <returns>The pass's output folder.</returns>
    private static string ProofOutput(string? pass)
    {
        using TestLayer read = TestLookup.Begin(Unfaked.Production);
        IEnvironment environment = ServiceLookup.Get<IEnvironment>();
        string root = environment.GetEnvironmentVariable("DENICE_AUDIO_PROOF_OUT") ?? Path.Combine(environment.GetBaseDirectory(), "audio-proof");
        return pass is null ? root : Path.Combine(root, pass);
    }

    /// <summary>
    /// Begins a proof pass's layer for its whole test process, with its home (<see cref="TestLookup.BeginForProcess(Unfaked, string)"/>)
    /// in the pass's <c>cache</c> folder in its output folder: the browser's cache and chromium.log stay with the proof's
    /// evidence, where eng/audio-proof/windows/run-proof.ps1 keeps chromium.log and removes the cache once the test process
    /// has ended, and nothing deletes them at exit while Chromium's helpers still hold chromium.log open.
    /// </summary>
    /// <param name="directory">The pass's output folder (<see cref="ProofOutput"/>).</param>
    /// <returns>The pass's layer; dispose it when the pass ends.</returns>
    private static TestLayer BeginPass(string directory) => TestLookup.BeginForProcess(Unfaked.Production, Path.Combine(directory, "cache"));

    private void Stage(string directory, string text)
    {
        // Kept on disk at every stage, so a run that ends the test host still shows how far it got.
        _output.WriteLine(text);
        _progress.Add(text);
        ServiceLookup.Get<IFileWriter>().WriteAllText(Path.Combine(directory, "progress.log"), string.Join('\n', _progress) + "\n\n" + AudioProofLog.Installed().Events);
    }
}
