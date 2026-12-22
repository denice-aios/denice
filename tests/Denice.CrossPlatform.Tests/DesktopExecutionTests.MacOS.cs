// Copyright (c) Denice.ai. All rights reserved.

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.Browser;
using Denice.CrossPlatform.Failures;
using Denice.CrossPlatform.MacOS.Browser;
using Denice.CrossPlatform.MacOS.Desktop;
using Denice.CrossPlatform.MacOS.Native;
using Denice.CrossPlatform.MacOS.Native.Hardware.Desktop;
using Denice.Desktop;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;
using Denice.Desktop.Frames;
using Denice.Desktop.Recording;
using Denice.Engine;
using Denice.TestHelpers;
using Denice.Updates;
using SkiaSharp;
using Xilium.CefGlue;
using Xunit;
using Xunit.Abstractions;

namespace Denice.CrossPlatform.Tests;

/// <summary>Exercises Cocoa on the process main thread using the instrumented product assemblies.</summary>
[Collection(CefFixtures.Name)]
public sealed partial class DesktopExecutionTests(ITestOutputHelper output)
{
    private const string SamplerPath = "/usr/bin/sample";
    private const int SampleSeconds = 5;

    /// <summary>
    /// Why the audio fixtures are unstable: on the hosted macOS runner the device stand-in's cycles come late (up to 50 ms),
    /// so the page's tones reach the mixer and the recording with dropouts. They need real Mac hardware. No signature that
    /// only this cause's failure carries is known yet, so they carry the Unstable traits without an UnstableAttribute and are
    /// never rerun.
    /// </summary>
    private const string HostedRunnerRealTimeAudio = "hosted runner misses real-time audio cycles https://github.com/denice-aios/denice/issues/81";

    /// <summary>The skip reason of the audio fixtures until they run on real Mac hardware (#81).</summary>
    private const string NeedsRealMacHardware = "Needs real Mac hardware: the hosted runner can't keep real-time audio on schedule (#81)";

    /// <summary>The basic recording's Diagnostics script (the specification's basic recording example): two seconds, then stop.</summary>
    private const string BasicRecordingScript = """
        language: denice-script/1
        run:
        - call:
            action: pause
            with:
              seconds: 2
        - call:
            action: application.stop
        - end:
        """;

    /// <summary>
    /// The recovery recording's Diagnostics script with two tones (the specification's Mac recovery recording): once the
    /// boot show and its sound are over, the measurement mark, a one-second 440 Hz tone, the web server's crash, the wait for
    /// its observed recovery within 30 s, the tone again, then at least six seconds from the mark, then the application's stop.
    /// </summary>
    private const string RecoveryToneScript = """
        language: denice-script/1
        run:
        - call:
            action: fixture.wait
            with:
              name: boot-audio-ended
              timeout: 45
        - call:
            action: diagnostics.mark
            with:
              name: recovery-measurement
        - call:
            action: diagnostics.audio.tone
            with:
              name: before
              frequencyHz: 440
              seconds: 1
              level: 0.25
              channel: both
              timeout: 5
        - call:
            action: webserver.application.crash
        - call:
            action: webserver.application.wait
            with:
              timeout: 30
        - call:
            action: diagnostics.audio.tone
            with:
              name: after
              frequencyHz: 440
              seconds: 1
              level: 0.25
              channel: both
              timeout: 5
        - call:
            action: diagnostics.wait
            with:
              since: recovery-measurement
              seconds: 6
        - call:
            action: application.stop
        - end:
        """;

    /// <summary>The recovery recording's Diagnostics script without tones (the specification's video-only variant).</summary>
    private const string RecoveryScript = """
        language: denice-script/1
        run:
        - call:
            action: fixture.wait
            with:
              name: boot-audio-ended
              timeout: 45
        - call:
            action: diagnostics.mark
            with:
              name: recovery-measurement
        - call:
            action: webserver.application.crash
        - call:
            action: webserver.application.wait
            with:
              timeout: 30
        - call:
            action: diagnostics.wait
            with:
              since: recovery-measurement
              seconds: 6
        - call:
            action: application.stop
        - end:
        """;

    /// <summary>The recovery script's tone.</summary>
    private const double ToneHertz = 440;

    /// <summary>The length of the recovery script's tone.</summary>
    private const double ToneSeconds = 1;

    /// <summary>Selects the software-graphics browser host (<see cref="SoftwareGraphicsChromiumHost"/>) for the scenario it prefixes.</summary>
    private const string SoftwareGraphicsPrefix = "software-";

    /// <summary>
    /// STOPGAP, deleted by #179 (the fixtures run inside the Rust entry): dyld loads the browser library into the fixture
    /// child before main, as the entry loads it before .NET starts (#161). Loaded later by .NET, after Metal and the frame
    /// threads run, CEF's allocator shim trapped a free from those threads in
    /// allocator_shim::TryFreeDefaultFallbackToFindZoneAndFree (exit 133): 6 of 60 children on macos-15-intel, 0 of 60 with
    /// this insert (run 47564971043). The child's bundle keeps CEF at the version folder's path (the protocol's
    /// browser.library).
    /// </summary>
    private const string InsertLibrariesVariable = "DYLD_INSERT_LIBRARIES";

    private static readonly TimeSpan SamplerTimeout = TimeSpan.FromSeconds(30);

    // The fixture child starts without the inherited DYLD_LIBRARY_PATH.
    private static readonly string[] RemovedEnvironment = ["DYLD_LIBRARY_PATH"];

    /// <summary>The colours the compositor page's button shows: red at first, blue once it sees the pointer, green once clicked.</summary>
    private enum ButtonColor
    {
        Red,
        Blue,
        Green,
    }

    // GPU: CEF's GPU process needs a Metal device that passes ANGLE's checks. Only the osx-arm64 leg runs it until Intel Mac
    // GPU hardware exists (Tim, 2026-11-29: "PULL GPU tests back to only osx-arm and linux-x64 until we have hardware").
    [Theory]
    [Trait("Category", "GpuHardware")]
    [InlineData("compositor")]
    [InlineData("desktop")]
    [InlineData("recovery")]
    [InlineData(ScreenSlice.Scenario)]
    [InlineData(DiagnosticsSlice.Scenario)]
    [InlineData(SecondBrowserScenario.Name)]
    public async Task NativeDesktopCompletesWithRenderedContent(string scenario)
    {
        using TestLayer layer = TestLookup.BeginReal();
        string directory = Path.Combine(ServiceLookup.Get<IEnvironment>().GetBaseDirectory(), "TestArtifacts", "desktop-" + scenario);
        string browserLibrary = Path.Combine(ServiceLookup.Get<IEnvironment>().GetBaseDirectory(), LoaderProtocol.BrowserLibraryMacOS);
        Dictionary<string, string> addedEnvironment = new(StringComparer.Ordinal) { [InsertLibrariesVariable] = browserLibrary };
        await FixtureChildProcess.RunToSuccessAsync(output, scenario, directory, RemovedEnvironment, CaptureHangSampleAsync, addedEnvironment);
    }

    /// <summary>
    /// Plays a page tone, page speech and a second tone in real CEF through the browser-audio redirection, silently, and
    /// checks each reaches the mixer at its pitch (<see cref="BrowserAudioFixture"/>).
    /// </summary>
    /// <returns>The fixture run.</returns>
    [Fact(Skip = NeedsRealMacHardware)]
    [Trait("Category", "GpuHardware")]
    [Trait(UnstableTraitDiscoverer.Trait, UnstableTraitDiscoverer.Unstable)]
    [Trait(UnstableTraitDiscoverer.CauseTrait, HostedRunnerRealTimeAudio)]
    public Task BrowserAudioReachesTheMixer() => NativeDesktopCompletesWithRenderedContent("browser-audio");

    /// <summary>
    /// Records a tone, the silence of a real web-server outage, and a tone again on the recovered page, silently: the
    /// desktop's browser mixer is pulled by an output that reaches no device. Denice's normal UI runs the two-tone recovery
    /// script (<see cref="RecoveryToneScript"/>): after the boot show and its sound, Diagnostics plays a 440 Hz tone in the
    /// page, crashes the web server's host, waits for its observed recovery and plays the tone again. The fixture then decodes
    /// the MP4 offline: one continuous audio track as long as the video, carrying the tone, silence at least as long as the
    /// observed outage, and the tone again.
    /// </summary>
    /// <returns>The fixture run.</returns>
    [Fact(Skip = NeedsRealMacHardware)]
    [Trait("Category", "GpuHardware")]
    [Trait(UnstableTraitDiscoverer.Trait, UnstableTraitDiscoverer.Unstable)]
    [Trait(UnstableTraitDiscoverer.CauseTrait, HostedRunnerRealTimeAudio)]
    public Task RecordingCarriesAudioAcrossARecovery() => NativeDesktopCompletesWithRenderedContent("recovery-audio");

    /// <summary>
    /// The same scenarios with Chromium rendering through SwiftShader (<see cref="SoftwareGraphicsChromiumHost"/>), for the
    /// Mac legs whose graphics Chromium's Metal renderer refuses (osx-x64: "GLDisplayEGL::Initialize failed"). The
    /// recovery-audio check of audio against video timing (within 0.1 s) stays GpuHardware: on the hosted Intel Mac with
    /// SwiftShader the audio track ran 0.103 s past the video (7.936 s against 7.833 s, CI 46476456030).
    /// </summary>
    /// <param name="scenario">The fixture scenario.</param>
    /// <returns>The fixture run.</returns>
    [Theory]
    [Trait("Category", "SoftwareGraphics")]
    [InlineData("browser-audio")]
    [InlineData("compositor")]
    [InlineData("desktop")]
    [InlineData("recovery")]
    [InlineData(SecondBrowserScenario.Name)]
    public Task NativeDesktopCompletesWithSoftwareGraphics(string scenario) => NativeDesktopCompletesWithRenderedContent(SoftwareGraphicsPrefix + scenario);

    /// <summary>Records the timed-out child's thread stacks with the system sampler before it is killed. Best effort: it never
    /// throws, it always stops and drains the sampler within its bound, and a failure is written beside the report.</summary>
    private static Task CaptureHangSampleAsync(int processId, string directory) =>
        FixtureChildProcess.RunCaptureToolAsync(
            SamplerPath,
            [
                processId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                SampleSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture),
                "-file",
                Path.Combine(directory, "hang-sample.txt"),
            ],
            SamplerTimeout,
            "The sampler",
            Path.Combine(directory, "hang-sample-status.txt"));

    /// <summary>Runs only a selected native fixture, on the OS main thread.</summary>
    /// <remarks>A managed exception it ends with is reported and exits it with <see cref="FixtureChildProcess.FailedExitCode"/>.</remarks>
    private static int Main(string[] args) => UnstableTests.Listed(args, typeof(DesktopExecutionTests).Assembly) ? 0 : FixtureChildProcess.RunMain(() => RunFixture(args));

    /// <summary>The fixture child's Main body.</summary>
    private static int RunFixture(string[] args)
    {
        // The fixture child's one scenario runs on a process-wide layer, which the threads CEF, AppKit and Core Audio start see.
        // Its home is its scenario's folder in the fixture's output folder, so the browser's cache and chromium.log stay with
        // the fixture's evidence. The offline audio verdict reads recorded evidence from its folder, which is never a home.
        using TestLayer layer = TestLookup.BeginForProcess(Unfaked.Production, args is ["audio-verdict", _] ? null : FixtureChildProcess.Home(args));
        FixtureChildProcess.Begin(layer);
        if (args.Length == 2 && string.Equals(args[0], "audio-verdict", StringComparison.Ordinal))
        {
            // Offline: re-scores recorded Windows/Linux proof evidence; no browser or device runs.
            ServiceLookup.Get<IConsole>().WriteLine(AudioProofOffline.Run(args[1]));
            return 0;
        }

        if (args.Length != 2)
        {
            return 2;
        }

        bool software = args[0].StartsWith(SoftwareGraphicsPrefix, StringComparison.Ordinal);
        string scenario = software ? args[0][SoftwareGraphicsPrefix.Length..] : args[0];
        if (scenario is not ("browser-audio" or "compositor" or "desktop" or "recovery" or "recovery-audio" or ScreenSlice.Scenario or DiagnosticsSlice.Scenario or FrameSignalScenario or SecondBrowserScenario.Name))
        {
            return 2;
        }

        if (software)
        {
            UseSoftwareGraphics(layer);
        }

        FixtureChildProcess.Stage($"start {args[0]}, process architecture {ServiceLookup.Get<IEnvironment>().GetProcessArchitecture()}");
        RunScenario(layer, scenario, args[1]);
        ServiceLookup.Get<IConsole>().WriteLine("Native fixture completed: " + args[0]);
        return 0;
    }

    /// <summary>Runs one validated fixture scenario on the fixture child's main thread.</summary>
    private static void RunScenario(TestLayer layer, string scenario, string directory)
    {
        if (string.Equals(scenario, "browser-audio", StringComparison.Ordinal))
        {
            BrowserAudioFixture.Run(layer, directory, FixtureChildProcess.Stage);
        }
        else if (string.Equals(scenario, SecondBrowserScenario.Name, StringComparison.Ordinal))
        {
            BrowserAudioFixture.RunSecondBrowser(layer, FixtureChildProcess.Stage);
        }
        else if (string.Equals(scenario, "compositor", StringComparison.Ordinal))
        {
            AssertCompositor(layer);
        }
        else if (string.Equals(scenario, ScreenSlice.Scenario, StringComparison.Ordinal))
        {
            // The screen's first slice, recorded on the Mac GPU (TestArtifacts/desktop-screen/screen-macos-*.mp4).
            RecordScreen(layer, directory, "screen", ScreenSlice.Run);
        }
        else if (string.Equals(scenario, DiagnosticsSlice.Scenario, StringComparison.Ordinal))
        {
            // The Diagnostics display driven by the core, recorded on the Mac GPU (TestArtifacts/desktop-diagnostics/diagnostics-macos-*.mp4).
            RecordScreen(layer, directory, "diagnostics", DiagnosticsSlice.Run);
        }
        else if (scenario is "recovery" or "recovery-audio")
        {
            AssertRecoveryContinuity(layer, directory, tone: string.Equals(scenario, "recovery-audio", StringComparison.Ordinal));
        }
        else if (string.Equals(scenario, FrameSignalScenario, StringComparison.Ordinal))
        {
            // The two-thread GPU ownership probe: a second Metal queue and a shared event on this Mac's GPU.
            RunFrameSignalProbe(FixtureChildProcess.Stage);
        }
        else
        {
            AssertDesktop(layer, directory);
        }
    }

    /// <summary>
    /// The basic recording: Denice's normal UI, served by the real application supervisor with the screen channel attached,
    /// recorded, while a Diagnostics script run from the boot show's thump, as a launch with <c>--run.diagnosticsScript</c>
    /// runs it (<see cref="FixtureScript"/>), pauses two seconds and asks for the application's normal shutdown, which
    /// finishes the recording. Diagnostics stays closed, since the script never opens it. Checks the script passed, then the
    /// desktop's exit, the recorder's error and the MP4's size.
    /// </summary>
    private static void AssertDesktop(TestLayer layer, string directory)
    {
        TimeProvider clock = ServiceLookup.Get<TimeProvider>();
        string recording = Path.Combine(directory, "desktop-" + NewId() + ".mp4");
        IPlatformDesktop desktop = ServiceLookup.Get<IPlatformDesktop>();
        FixtureChildProcess.Stage("desktop run");
        _ = layer.Settings(s => s.Run(recording));
        using FixtureScript script = FixtureScript.Load(BasicRecordingScript);
        IApplicationSession application = ServiceLookup.Get<ApplicationSessionMaker>()(address => FixtureChildProcess.Stage("application page ready at " + address), null);
        using var release = application as IDisposable;
        script.Show(application, FixtureChildProcess.Stage);
        int exit = desktop.RunAndShutDown(run => run.Run(application, script.Timeline(clock.GetTimestamp(), _ => { }, () => { })));
        _ = script.Passed();
        Assert.Equal(0, exit);
        RecordingAssert.NoError(desktop.LastRecordingError);
        Assert.True(ServiceLookup.Get<IFileReader>().ReadAllBytes(recording).Length > 1024, "The finalized recording must contain encoded frame data.");
        ServiceLookup.Get<IConsole>().WriteLine(desktop.LastFrameStatistics);
        ServiceLookup.Get<IConsole>().WriteLine("Recording artifact: " + recording);
    }

    /// <summary>
    /// Records a screen slice on the Mac GPU (<see cref="ScreenSlice"/> or <see cref="DiagnosticsSlice"/>) to
    /// TestArtifacts/desktop-{name}/{name}-macos-*.mp4.
    /// </summary>
    private static void RecordScreen(TestLayer layer, string directory, string name, Func<TestLayer, TimeProvider, Action<string>, Func<IApplicationSession, IStartupTimeline, int>, Func<string>, BootSeen> slice)
    {
        TimeProvider clock = ServiceLookup.Get<TimeProvider>();
        string id = NewId();
        string recording = Path.Combine(directory, name + "-macos-" + id + ".mp4");
        IPlatformDesktop desktop = ServiceLookup.Get<IPlatformDesktop>();
        _ = layer.Settings(ScreenSlice.Settings).Settings(s => s.Run(recording));
        BootSeen seen = slice(layer, clock, FixtureChildProcess.Stage, (application, startup) => desktop.RunAndShutDown(run => run.Run(application, startup)), () => desktop.LastFrameStatistics);

        ScreenSlice.AssertRecordedInSync(recording, desktop.LastRecordingError, desktop.LastFrameStatistics, seen, new MacRecordingDecoder());
    }

    /// <summary>
    /// Records Denice's normal UI through a real failure of its web server and the recovery the supervisor makes, driven by
    /// the recovery script (<see cref="RecoveryToneScript"/>, or <see cref="RecoveryScript"/> without tones): the window,
    /// browser and recording must stay alive, the recording must keep one continuous 60 FPS timeline of at least the
    /// script's six measured seconds, and the run must end normally through the script's stop. The outage is the one the run
    /// observed: from the failed host's stop to the replacement's readiness, input check included, as the run's lines give
    /// them on the clock.
    /// </summary>
    private static void AssertRecoveryContinuity(TestLayer layer, string directory, bool tone)
    {
        TimeProvider clock = ServiceLookup.Get<TimeProvider>();
        RunLines lines = RunLines.Tap(layer);
        IConsole console = ServiceLookup.Get<IConsole>();
        string recording = Path.Combine(directory, "recovery-" + NewId() + ".mp4");

        // The tone run plays its page audio through an output that pulls the mixer like a device and reaches none.
        using FakeMixerOutput? silent = tone ? MixerHarness.SilentCoreAudioOutput() : null;
        if (silent is not null)
        {
            _ = layer.Use<IMixerOutput>(silent);
        }

        IPlatformDesktop desktop = ServiceLookup.Get<IPlatformDesktop>();
        var showFinished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<long> bootAudioEnded = BootAudio.EndedAsync(showFinished.Task, clock);
        using FixtureScript script = FixtureScript.Load(tone ? RecoveryToneScript : RecoveryScript, new Dictionary<string, Task>(StringComparer.Ordinal) { ["boot-audio-ended"] = bootAudioEnded }, clock);
        IApplicationSession application = ServiceLookup.Get<ApplicationSessionMaker>()(address => FixtureChildProcess.Stage("application page ready at " + address), null);
        using var release = application as IDisposable;
        script.Show(application, FixtureChildProcess.Stage);
        IStartupTimeline startup = script.Timeline(clock.GetTimestamp(), _ => { }, () => showFinished.TrySetResult());
        FixtureChildProcess.Stage("recovery run");
        long started = clock.GetTimestamp();
        _ = layer.Settings(s => s.Run(recording));
        int exit = desktop.RunAndShutDown(run => run.Run(application, startup));
        double seconds = clock.GetElapsedTime(started).TotalSeconds;
        console.WriteLine(desktop.LastFrameStatistics);
        console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Recovery run lasted {seconds:F2} s. Recording artifact: {recording}"));
        if (silent is { } output)
        {
            console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Silent output ({MixerHarness.CoreAudioBufferFrames}-frame buffer): {output.Cycles} cycles, {output.Wakes} wakes, {output.LateWakes} wakes a whole buffer late, {output.SkippedCycles} skipped cycles, longest late {output.LongestLate.TotalMilliseconds:F1} ms."));
        }

        Assert.Equal(0, exit);
        RecordingAssert.NoError(desktop.LastRecordingError);
        Assert.Null(desktop.LastAudioError);
        Assert.True(application.Stopped.IsCompleted, "The desktop must stop the session before it closes.");
        Assert.True(ServiceLookup.Get<IFileReader>().ReadAllBytes(recording).Length > 1024, "The finalized recording must contain encoded frame data.");

        // The script passed: the crash failed the live host, the wait observed its loss and the replacement's recovery, and
        // with tones each tone played in a running audio context (the module refuses one that stays suspended).
        _ = script.Passed();
        ObservedOutage outage = ObservedOutage.Read(lines);
        console.WriteLine(outage.ToString());

        // The script's measured interval lasts at least six seconds from its mark, through the outage. Each frame stays on
        // screen until the next one through every missed slot, so the video is one continuous timeline of at least those six
        // seconds; window setup and browser shutdown lie outside the recording.
        Assert.True(seconds >= 6, "The run must last through the script's six measured seconds, through the outage.");
        double timeline = Mp4VideoTiming.Read(ServiceLookup.Get<IFileReader>().ReadAllBytes(recording)).DurationSeconds.Sum();
        Assert.True(timeline >= 6, string.Create(CultureInfo.InvariantCulture, $"Expected one continuous video timeline of at least six seconds through the outage; it is {timeline:F3} s."));
        if (tone)
        {
            AssertToneSilenceTone(recording, outage, outage.MovieSeconds(bootAudioEnded.GetAwaiter().GetResult()));
        }
    }

    /// <summary>
    /// Decodes the recording offline and checks its audio: one audio track beside the video, presenting from movie time zero
    /// for the video's whole length; after the boot show and its sound, exactly two 440 Hz tones of one second, with silence
    /// between them for at least the observed outage.
    /// </summary>
    private static void AssertToneSilenceTone(string recording, ObservedOutage outage, double measuredFrom)
    {
        IConsole console = ServiceLookup.Get<IConsole>();
        IReadOnlyList<Mp4Track> tracks = Mp4Track.Read(ServiceLookup.Get<IFileReader>().ReadAllBytes(recording));
        console.WriteLine("MP4 tracks: " + string.Join("; ", tracks));
        Mp4Track video = Assert.Single(tracks, track => string.Equals(track.Handler, "vide", StringComparison.Ordinal));
        Mp4Track audio = Assert.Single(tracks, track => string.Equals(track.Handler, "soun", StringComparison.Ordinal));
        Assert.False(audio.StartsWithEmptyEdit, "The audio track starts after the video: " + audio);
        Assert.True(Math.Abs(audio.DurationSeconds - video.DurationSeconds) <= 0.1, "The audio track does not cover the video: " + audio + " / " + video);

        float[] left = MacRecordingDecoder.DecodeLeftChannel(recording, out int sampleRate);
        Assert.True(left.Length >= video.DurationSeconds * sampleRate * 0.98, "The decoded audio is shorter than the video.");

        // The diagnostic tones are looked for after the boot show and its sound, in the script's measured interval.
        int from = (int)Math.Round(measuredFrom * sampleRate);
        Assert.InRange(from, 0, left.Length);
        float[] measured = left[from..];
        IReadOnlyList<ToneSegment> tones = ToneSegment.Find(measured, sampleRate);
        console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Decoded {left.Length / (double)sampleRate:F2} s at {sampleRate} Hz; measured from {measuredFrom:F3} s, after the boot show and its sound; tones from there: {string.Join(", ", tones)}"));
        foreach (ToneSegment segment in tones)
        {
            IReadOnlyList<double> jumps = segment.Discontinuities(measured, sampleRate, ToneHertz);
            console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Tone at {segment.StartSeconds:F3} s: {jumps.Count} discontinuities at {string.Join(", ", jumps.Take(40).Select(at => (at * 1000).ToString("F1", CultureInfo.InvariantCulture)))} ms from its start."));
        }

        Assert.True(tones.Count == 2, "Expected the tone before the outage and the tone after the recovery: " + string.Join(", ", tones));
        foreach (ToneSegment segment in tones)
        {
            Assert.InRange(segment.Hertz, ToneHertz - 20, ToneHertz + 20);
            Assert.InRange(segment.Seconds, ToneSeconds - 0.15, ToneSeconds + 0.15);
        }

        double silence = tones[1].StartSeconds - tones[0].EndSeconds;
        Assert.True(silence >= outage.Seconds, string.Create(CultureInfo.InvariantCulture, $"The silence between the tones must span the observed outage ({outage.Seconds:F3} s); it lasted {silence:F3} s."));
    }

    private static void AssertCompositor(TestLayer layer)
    {
        // The registered window, which the frames present to.
        using var window = (MacGpuWindow)ServiceLookup.Get<IDesktopWindow>();
        window.Open(MacGpuWindow.Width, MacGpuWindow.Height, new CallbackFailures());
        FixtureChildProcess.Stage("application and GPU window created");
        DesktopFrames frames = DesktopFrames.Create(window, RecordingPipeline.Create(), FrameStatistics.Create(), BootShow.Create(), composition: null);

        // This thread is both the main thread, which imports, and the frames thread, which draws.
        frames.BeginDrawing();
        try
        {
            // No page reports a slot here: the orb is drawn in the centred slot the None layout gives it.
            frames.OrbSlot = CenteredOrbSlot.In(window.PointSize);

            // The boot show's tight orb fades in from the first frame, so both frames come after its fade: the tight orb at
            // the mark beat's start, then the core becoming the mark.
            byte[] first = ReadRenderedFrame(window, frames, BootShow.MarkFrom);
            byte[] second = ReadRenderedFrame(window, frames, BootShow.MarkFrom + 0.4);
            Assert.True(
                first.Where((value, index) => value != second[index]).Take(101).Count() > 100,
                "The native orb must change rendered pixels as its animation advances.");
            SKSizeI recorded = frames.Composition;
            int center = ((recorded.Height / 2 * recorded.Width) + (recorded.Width / 2)) * 4;
            Assert.False(
                first.AsSpan(center, 3).SequenceEqual(first.AsSpan(0, 3)),
                "The center of the rendered orb must differ from the background.");
            FixtureChildProcess.Stage("native frames rendered");
            AssertBrowserContent(layer, window, frames);
            ServiceLookup.Get<IConsole>().WriteLine($"Native rendered content: {recorded.Width}x{recorded.Height}.");
        }
        finally
        {
            frames.EndDrawing();
        }
    }

    private static void AssertBrowserContent(TestLayer layer, MacGpuWindow window, DesktopFrames frames)
    {
        TimeProvider clock = ServiceLookup.Get<TimeProvider>();
        const string html = "<html><body style='margin:0;background:transparent'><button onmousemove=\"if(this.style.background==='red')this.style.background='blue'\" onclick=\"this.style.background='lime'\" style='border:0;background:red;width:150px;height:80px'>Click</button></body></html>";
        FixtureChildProcess.Stage("browser create");
        var frameStats = new FrameLog();
        IPlatformBrowserFrameSink sink = RecordingFrameSink.Create(
            frameStats,
            (Handle frame, CefColorType format, int width, int height, int visibleX, int visibleY, int visibleWidth, int visibleHeight, bool popup) =>
            {
                if (DesktopFrames.TryVisible(width, height, visibleX, visibleY, visibleWidth, visibleHeight, out SkiaSharp.SKRect visible))
                {
                    frames.Import(popup ? BrowserLayer.Popup : BrowserLayer.Page, frame, format, width, height, visible);
                }
            },
            frames.Popup);

        // The browser always redirects its audio into the mixer, which starts first. The page plays nothing; the mixer's
        // output pulls it like a device and reaches none.
        using FakeMixerOutput silent = MixerHarness.SilentCoreAudioOutput();
        _ = layer.Use(sink).Use<IMixerOutput>(silent);
        using BrowserMixer mixer = ServiceLookup.Get<BrowserMixer>();
        mixer.Start(clock);
        IPlatformBrowser browser = ServiceLookup.Get<IPlatformBrowser>();
        try
        {
            browser.Start(new Uri("data:text/html," + Uri.EscapeDataString(html)), MacGpuWindow.Width, MacGpuWindow.Height);
            FixtureChildProcess.Stage("browser started");
            WaitForColor(browser, window, frames, frameStats, ButtonColor.Red);
            FixtureChildProcess.Stage("browser content rendered");
            Assert.True(browser.IsReady);

            // Chromium drops input without notice until the page is ready for it, which can be after the first frame is
            // painted. The button turns blue when it sees the pointer, so moves are sent until it does; then the click
            // cannot be lost.
            WaitForColor(browser, window, frames, frameStats, ButtonColor.Blue, () => browser.MouseMove(40, 40, false));
            browser.MouseClick(40, 40, 0, false, 1);
            browser.MouseClick(40, 40, 0, true, 1);
            WaitForColor(browser, window, frames, frameStats, ButtonColor.Green);
        }
        finally
        {
            browser.RequestClose();
            long start = clock.GetTimestamp();
            while (!browser.IsClosed && clock.GetElapsedTime(start).TotalSeconds < 10)
            {
                browser.Pump();
                Task.Delay(TimeSpan.FromMilliseconds(5), clock).GetAwaiter().GetResult();
            }

            Assert.True(browser.IsClosed, "CEF must complete browser closure before shutdown.");
            browser.Shutdown();
        }

        Assert.True(silent.Cycles > 0, "the started mixer pulled its output while the browser ran");
        mixer.Stop();
        Assert.False(silent.IsStarted, "stopping the mixer releases its output");
    }

    private static void WaitForColor(IPlatformBrowser browser, MacGpuWindow window, DesktopFrames frames, FrameLog frameStats, ButtonColor color, Action? eachRead = null)
    {
        string name = color switch
        {
            ButtonColor.Blue => "blue",
            ButtonColor.Green => "green",
            _ => "red",
        };
        TimeProvider clock = ServiceLookup.Get<TimeProvider>();
        long start = clock.GetTimestamp();
        int bestMatches = 0;
        bool sawFrame = false;
        bool sawReady = false;
        while (clock.GetElapsedTime(start).TotalSeconds < 15)
        {
            browser.PumpAndBeginFrame();
            if (!sawFrame && frameStats.Frames > 0)
            {
                sawFrame = true;
                FixtureChildProcess.Stage($"{name} wait: accelerated frame seen, {frameStats.Frames} so far, last {frameStats.LastWidth}x{frameStats.LastHeight}");
            }

            if (!sawReady && browser.IsReady)
            {
                sawReady = true;
                FixtureChildProcess.Stage($"{name} wait: page ready");
            }

            eachRead?.Invoke();
            int matches = CountMatching(ReadRenderedFrame(window, frames, 1), color);
            bestMatches = Math.Max(bestMatches, matches);
            if (matches > 500)
            {
                return;
            }

            Task.Delay(TimeSpan.FromMilliseconds(5), clock).GetAwaiter().GetResult();
        }

        string failure = color switch
        {
            ButtonColor.Red => "The composed browser button never became red.",
            ButtonColor.Blue => "Moving the pointer over the browser button never turned it blue.",
            _ => "Clicking the browser button did not render green pixels.",
        };

        Assert.Fail(failure
            + $" Accelerated frames received: {frameStats.Frames} (last {frameStats.LastWidth}x{frameStats.LastHeight}, format {frameStats.LastFormat}, popup {frameStats.LastPopup}); page ready: {browser.IsReady}; most matching pixels in one read: {bestMatches}.");
    }

    // Counts the pixels of a colour in a frame whose bytes are blue, green, red, alpha: one channel full, the other two empty.
    private static int CountMatching(byte[] pixels, ButtonColor color)
    {
        (int full, int emptyA, int emptyB) = color switch
        {
            ButtonColor.Blue => (0, 1, 2),
            ButtonColor.Green => (1, 0, 2),
            _ => (2, 0, 1),
        };
        int matches = 0;
        for (int index = 0; index < pixels.Length; index += 4)
        {
            if (pixels[index + full] > 220 && pixels[index + emptyA] < 35 && pixels[index + emptyB] < 35)
            {
                matches++;
            }
        }

        return matches;
    }

    private static byte[] ReadRenderedFrame(MacGpuWindow window, DesktopFrames frames, double seconds)
    {
        SKSizeI size = frames.Composition;
        int stride = checked(size.Width * 4);
        byte[] pixels = new byte[checked(stride * size.Height)];
        using (window.BeginIteration())
        {
            frames.Present(seconds);
            window.ReadFrame(pixels, stride, size);
        }

        return pixels;
    }

    /// <summary>A new random identifier for an artifact or cache name.</summary>
    private static string NewId() => ServiceLookup.Get<IRandomGenerator>().NewGuid().ToString("N");

    /// <summary>
    /// Runs the scenario with Chromium on SwiftShader (<see cref="SoftwareGraphicsChromiumHost"/>). SwiftShader renders on
    /// the CPU, so the product's check for Chromium's Metal renderer, which the window runs as it opens, does not apply: the
    /// layer reports no machine model and a Mac2-family renderer, which the check passes.
    /// </summary>
    /// <param name="layer">The fixture child's layer.</param>
    private static void UseSoftwareGraphics(TestLayer layer) =>
        _ = layer.Wrap<IChromiumHost>(real => new SoftwareGraphicsChromiumHost(real, SoftwareGraphicsChromiumHost.SwiftShader))
            .Wrap<IPlatformSystem>(real => new NoMachineModel(real))
            .Use<IMetalRendererProbe>(new FakeMetalRendererProbe { Facts = new MetalRendererFacts("SwiftShader", true, true) });

    /// <summary>The real system readings without the machine model, so the renderer check's model rule does not apply.</summary>
    private sealed class NoMachineModel(IPlatformSystem real) : IPlatformSystem
    {
        public string? GetMachineModel() => null;

        public OperatingSystemReading ReadOperatingSystem() => real.ReadOperatingSystem();

        public ProcessorReading ReadProcessor() => real.ReadProcessor();
    }
}
