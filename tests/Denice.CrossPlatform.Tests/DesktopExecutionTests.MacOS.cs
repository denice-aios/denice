// Copyright (c) Denice.ai. All rights reserved.

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Denice.Abstractions.Contracts;
using Denice.CrossPlatform.Browser;
using Denice.CrossPlatform.MacOS.Browser;
using Denice.CrossPlatform.MacOS.Desktop;
using Denice.CrossPlatform.MacOS.Native;
using Denice.Desktop;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;
using Denice.Desktop.Frames;
using Denice.Desktop.Recording;
using Denice.TestHelpers;
using Xunit;
using Xunit.Abstractions;

namespace Denice.CrossPlatform.Tests;

/// <summary>Exercises Cocoa on the process main thread using the instrumented product assemblies.</summary>
[Collection(CefFixtures.Name)]
public sealed class DesktopExecutionTests(ITestOutputHelper output)
{
    private const string SamplerPath = "/usr/bin/sample";
    private const int SampleSeconds = 5;

    /// <summary>
    /// The recovery page for the audio check. Chromium's autoplay policy keeps an AudioContext suspended until a user
    /// gesture, so the page waits for play(), which the fixture's driver calls with a gesture through the debug port on each
    /// load; play() starts a one-second 440 Hz tone 0.5 s later.
    /// </summary>
    private const string RecoveryTonePage = "<html><body style='margin:0;background:transparent'><button style='background:red;width:150px;height:80px'>Recovery fixture</button>"
        + "<script>window.play=()=>{if(window.played)return 'already';window.played=true;const c=new AudioContext({sampleRate:48000});"
        + "return c.resume().then(()=>{const o=c.createOscillator(),g=c.createGain();g.gain.value=0.25;o.frequency.value=440;"
        + "o.connect(g).connect(c.destination);o.start(c.currentTime+0.5);o.stop(c.currentTime+1.5);return c.state;});};</script></body></html>";

    /// <summary>
    /// Why the audio fixtures are unstable: on the hosted macOS runner the device stand-in's cycles come late (up to 50 ms),
    /// so the page's tones reach the mixer and the recording with dropouts. They need real Mac hardware.
    /// </summary>
    private const string HostedRunnerRealTimeAudio = "hosted runner misses real-time audio cycles https://github.com/denice-aios/denice/issues/81";

    /// <summary>The skip reason of the audio fixtures until they run on real Mac hardware (#81).</summary>
    private const string NeedsRealMacHardware = "Needs real Mac hardware: the hosted runner can't keep real-time audio on schedule (#81)";

    /// <summary>The local debugging port the recovery-audio driver uses to call play() with a user gesture.</summary>
    private const int RecoveryAudioDebugPort = 9224;

    /// <summary>The recovery page's tone.</summary>
    private const double ToneHertz = 440;

    /// <summary>The length of the recovery page's tone.</summary>
    private const double ToneSeconds = 1;

    /// <summary>Selects the software-graphics browser host (<see cref="SoftwareGraphicsChromiumHost"/>) for the scenario it prefixes.</summary>
    private const string SoftwareGraphicsPrefix = "software-";

    /// <summary>When, after the session starts, the scripted outage begins and the restarted server is ready again.</summary>
    private static readonly TimeSpan OutageAt = TimeSpan.FromSeconds(2.5);

    private static readonly TimeSpan RestartAt = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan SamplerTimeout = TimeSpan.FromSeconds(30);

    // The fixture child starts without the inherited DYLD_LIBRARY_PATH.
    private static readonly string[] RemovedEnvironment = ["DYLD_LIBRARY_PATH"];

    // GPU: CEF's GPU process needs a Metal device that passes ANGLE's checks. Only the osx-arm64 leg runs it until Intel Mac
    // GPU hardware exists (Tim, 2026-11-29: "PULL GPU tests back to only osx-arm and linux-x64 until we have hardware").
    [Theory]
    [Trait("Category", "GpuHardware")]
    [InlineData("compositor")]
    [InlineData("desktop")]
    [InlineData("recovery")]
    [InlineData(ScreenSlice.Scenario)]
    [InlineData(DiagnosticsSlice.Scenario)]
    public async Task NativeDesktopCompletesWithRenderedContent(string scenario)
    {
        ISystemServices services = SystemServicesBuilder.Real().Build();
        string directory = Path.Combine(services.Environment.GetBaseDirectory(), "TestArtifacts", "desktop-" + scenario);
        int exitCode = await FixtureChildProcess.RunAsync(services, output, scenario, directory, RemovedEnvironment, (processId, artifacts) => CaptureHangSampleAsync(services, processId, artifacts));
        Assert.Equal(0, exitCode);
    }

    /// <summary>
    /// Plays a page tone, page speech and a second tone in real CEF through the browser-audio redirection, silently, and
    /// checks each reaches the mixer at its pitch (<see cref="BrowserAudioFixture"/>).
    /// </summary>
    /// <returns>The fixture run.</returns>
    [Fact(Skip = NeedsRealMacHardware)]
    [Trait("Category", "GpuHardware")]
    [Trait(TestStability.Trait, TestStability.Unstable)]
    [Trait(TestStability.CauseTrait, HostedRunnerRealTimeAudio)]
    public Task BrowserAudioReachesTheMixer() => NativeDesktopCompletesWithRenderedContent("browser-audio");

    /// <summary>
    /// Records a tone, the scripted outage's silence, and a tone again after the restart reloads the page, silently: the
    /// desktop's browser mixer is pulled by an output that reaches no device. The fixture calls the page's play() with a user
    /// gesture on each load through the debug port, then decodes the MP4 offline: one continuous audio track as long as the
    /// video, carrying a 440 Hz tone, silence through the outage, and the tone again.
    /// </summary>
    /// <returns>The fixture run.</returns>
    [Fact(Skip = NeedsRealMacHardware)]
    [Trait("Category", "GpuHardware")]
    [Trait(TestStability.Trait, TestStability.Unstable)]
    [Trait(TestStability.CauseTrait, HostedRunnerRealTimeAudio)]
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
    public Task NativeDesktopCompletesWithSoftwareGraphics(string scenario) => NativeDesktopCompletesWithRenderedContent(SoftwareGraphicsPrefix + scenario);

    /// <summary>Records the timed-out child's thread stacks with the system sampler before it is killed. Best effort: it never
    /// throws, it always stops and drains the sampler within its bound, and a failure is written beside the report.</summary>
    private static async Task CaptureHangSampleAsync(ISystemServices services, int processId, string directory)
    {
        string? failure = null;
        try
        {
            string[] arguments =
            [
                processId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                SampleSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture),
                "-file",
                Path.Combine(directory, "hang-sample.txt"),
            ];
            using ITestProcess sampler = TestProcess.Start(new TestProcessStart(SamplerPath, arguments, [], RedirectInput: false, RedirectOutput: true, RedirectError: true));
            Task<string> samplerOutput = FixtureChildProcess.ReadTextAsync(sampler.StandardOutput);
            Task<string> samplerError = FixtureChildProcess.ReadTextAsync(sampler.StandardError);
            try
            {
                _ = await sampler.WaitForExitAsync(SamplerTimeout, services.Clock).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                failure = $"The sampler did not finish within {SamplerTimeout.TotalSeconds} s and was stopped.";
            }
            finally
            {
                if (!sampler.HasExited)
                {
                    sampler.Kill(entireTree: true);
                    _ = await sampler.WaitForExitAsync(FixtureChildProcess.CleanupTimeout, services.Clock).ConfigureAwait(false);
                }

                _ = await Task.WhenAll(samplerOutput, samplerError).WaitAsync(FixtureChildProcess.CleanupTimeout, services.Clock).ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException or TimeoutException)
        {
            // The sampler's start, its bounded wait and its output each fail only in these ways; anything else is a fixture bug.
            failure = "Sampling failed: " + exception.Message;
        }

        if (failure is null)
        {
            return;
        }

        try
        {
            await services.FileSystem.GetFileWriter().WriteAllBytesAsync(Path.Combine(directory, "hang-sample-status.txt"), Encoding.UTF8.GetBytes(failure), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The status note is diagnostic only; the timeout failure and fixture cleanup proceed without it.
        }
    }

    /// <summary>Runs only a selected native fixture, on the OS main thread.</summary>
    private static int Main(string[] args)
    {
        ISystemServices services = SystemServicesBuilder.Real().Build();
        FixtureChildProcess.Begin(services);
        if (args.Length == 2 && string.Equals(args[0], "audio-verdict", StringComparison.Ordinal))
        {
            // Offline: re-scores recorded Windows/Linux proof evidence; no browser or device runs.
            services.Console.WriteLine(AudioProofOffline.Run(services, args[1]));
            return 0;
        }

        if (args.Length != 2)
        {
            return 2;
        }

        bool software = args[0].StartsWith(SoftwareGraphicsPrefix, StringComparison.Ordinal);
        string scenario = software ? args[0][SoftwareGraphicsPrefix.Length..] : args[0];
        if (scenario is not ("browser-audio" or "compositor" or "desktop" or "recovery" or "recovery-audio" or ScreenSlice.Scenario or DiagnosticsSlice.Scenario))
        {
            return 2;
        }

        FixtureBrowser browser = software ? FixtureBrowser.Software() : FixtureBrowser.Product();
        FixtureChildProcess.Stage(services, $"start {args[0]}, process architecture {services.Environment.GetProcessArchitecture()}");
        if (string.Equals(scenario, "browser-audio", StringComparison.Ordinal))
        {
            BrowserAudioFixture.Run(services, browser.Chromium, args[1], stage => FixtureChildProcess.Stage(services, stage));
        }
        else if (string.Equals(scenario, "compositor", StringComparison.Ordinal))
        {
            AssertCompositor(services, browser, args[1]);
        }
        else if (string.Equals(scenario, ScreenSlice.Scenario, StringComparison.Ordinal))
        {
            // The screen's first slice, recorded on the Mac GPU (TestArtifacts/desktop-screen/screen-macos-*.mp4).
            RecordScreen(services, browser, args[1], "screen", ScreenSlice.RunSeconds, ScreenSlice.Run);
        }
        else if (string.Equals(scenario, DiagnosticsSlice.Scenario, StringComparison.Ordinal))
        {
            // The Diagnostics display driven by the core, recorded on the Mac GPU (TestArtifacts/desktop-diagnostics/diagnostics-macos-*.mp4).
            RecordScreen(services, browser, args[1], "diagnostics", DiagnosticsSlice.RunSeconds, (clock, stage, run, statistics) => DiagnosticsSlice.Run(clock, services.Random.NewGuid().ToString("N"), stage, run, statistics));
        }
        else if (scenario is "recovery" or "recovery-audio")
        {
            AssertRecoveryContinuity(services, browser, args[1], tone: string.Equals(scenario, "recovery-audio", StringComparison.Ordinal));
        }
        else
        {
            AssertDesktop(services, browser, args[1]);
        }

        services.Console.WriteLine("Native fixture completed: " + args[0]);
        return 0;
    }

    private static void AssertDesktop(ISystemServices services, FixtureBrowser browser, string directory)
    {
        string recording = Path.Combine(directory, "desktop-" + services.Random.NewGuid().ToString("N") + ".mp4");
        string cache = Path.Combine(directory, "cache-" + services.Random.NewGuid().ToString("N"));
        const string html = "<html><body style='margin:0;background:transparent'><button style='background:red;width:150px;height:80px'>Native fixture</button></body></html>";
        IPlatformDesktop desktop = DesktopRun.Create(browser.CreateDesktopHost(null));
        FixtureChildProcess.Stage(services, "desktop run");
        int exit = desktop.Run(FixedApplicationSession.Create(new Uri("data:text/html," + Uri.EscapeDataString(html))), QuietStartup.Create(services.Clock), recording, 2, services.Clock, cache, 0, TimeSpan.FromSeconds(10));
        Assert.Equal(0, exit);
        Assert.Null(desktop.LastRecordingError);
        Assert.True(services.FileSystem.GetFileReader().ReadAllBytes(recording).Length > 1024, "The finalized recording must contain encoded frame data.");
        services.Console.WriteLine(desktop.LastFrameStatistics);
        services.Console.WriteLine("Recording artifact: " + recording);
    }

    /// <summary>
    /// Records a screen slice on the Mac GPU (<see cref="ScreenSlice"/> or <see cref="DiagnosticsSlice"/>) to
    /// TestArtifacts/desktop-{name}/{name}-macos-*.mp4.
    /// </summary>
    private static void RecordScreen(ISystemServices services, FixtureBrowser browser, string directory, string name, double seconds, Action<TimeProvider, Action<string>, Func<IApplicationSession, IStartupTimeline, int>, Func<string>> slice)
    {
        string id = services.Random.NewGuid().ToString("N");
        string recording = Path.Combine(directory, name + "-macos-" + id + ".mp4");
        IPlatformDesktop desktop = DesktopRun.Create(browser.CreateDesktopHost(null));
        string cache = Path.Combine(directory, "cache-" + id);
        slice(services.Clock, text => FixtureChildProcess.Stage(services, text), (application, startup) => desktop.Run(application, startup, recording, seconds, services.Clock, cache, ScreenSlice.DebugPort, TimeSpan.FromSeconds(10)), () => desktop.LastFrameStatistics);
        ScreenSlice.AssertRecorded(services, recording, desktop.LastRecordingError, desktop.LastFrameStatistics);
    }

    /// <summary>
    /// Records through a scripted server outage and restart: the window, browser and recording must stay alive, the
    /// recording must keep one continuous 60 FPS timeline, and the run must end normally after its duration.
    /// </summary>
    private static void AssertRecoveryContinuity(ISystemServices services, FixtureBrowser browser, string directory, bool tone)
    {
        string recording = Path.Combine(directory, "recovery-" + services.Random.NewGuid().ToString("N") + ".mp4");
        string cache = Path.Combine(directory, "cache-" + services.Random.NewGuid().ToString("N"));
        string html = tone ? RecoveryTonePage : "<html><body style='margin:0;background:transparent'><button style='background:red;width:150px;height:80px'>Recovery fixture</button></body></html>";
        IApplicationSession session = ScriptedOutageSession.Create(new Uri("data:text/html," + Uri.EscapeDataString(html)), services.Clock, OutageAt, RestartAt);

        // The tone run plays its page audio through an output that pulls the mixer like a device and reaches none.
        FakeMixerOutput? silent = null;
        IPlatformDesktop desktop = DesktopRun.Create(browser.CreateDesktopHost(tone ? cycle => silent = MixerHarness.SilentCoreAudioOutput(cycle) : null));
        using var stopPlaying = new CancellationTokenSource();
        Task<int> plays = tone ? Task.Run(() => PlayOnEachLoadAsync(services.Clock, stopPlaying.Token)) : Task.FromResult(0);
        FixtureChildProcess.Stage(services, "recovery run");
        long started = services.Clock.GetTimestamp();
        int exit = desktop.Run(session, QuietStartup.Create(services.Clock), recording, 6, services.Clock, cache, tone ? RecoveryAudioDebugPort : 0, TimeSpan.FromSeconds(10));
        double seconds = services.Clock.GetElapsedTime(started).TotalSeconds;
        stopPlaying.Cancel();
        int played = plays.WaitAsync(TimeSpan.FromSeconds(30), services.Clock).GetAwaiter().GetResult();
        services.Console.WriteLine(desktop.LastFrameStatistics);
        services.Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Recovery run lasted {seconds:F2} s. Recording artifact: {recording}"));
        if (silent is { } output)
        {
            services.Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Silent output ({MixerHarness.CoreAudioBufferFrames}-frame buffer): {output.Cycles} cycles, {output.Wakes} wakes, {output.LateWakes} wakes a whole buffer late, {output.SkippedCycles} skipped cycles, longest late {output.LongestLate.TotalMilliseconds:F1} ms."));
        }

        Assert.Equal(0, exit);
        Assert.Null(desktop.LastRecordingError);
        Assert.Null(desktop.LastAudioError);
        Assert.True(session.Stopped.IsCompleted, "The desktop must stop the session before it closes.");
        Assert.True(services.FileSystem.GetFileReader().ReadAllBytes(recording).Length > 1024, "The finalized recording must contain encoded frame data.");

        // The duration counts from the first application page, so the recording runs past the 2.5–4 s outage. The
        // encoder holds the last image through every missed slot, so one continuous timeline has 60 encoded frames per
        // second for at least those six seconds; window setup and browser shutdown lie outside the recording.
        Assert.True(seconds >= 6, "The duration must count from the first application page, through the outage.");
        Match encoded = Regex.Match(desktop.LastFrameStatistics, "encoded (?<frames>\\d+) frames including holds", RegexOptions.ExplicitCapture, TimeSpan.FromSeconds(1));
        Assert.True(encoded.Success, desktop.LastFrameStatistics);
        long frames = long.Parse(encoded.Groups["frames"].Value, CultureInfo.InvariantCulture);
        Assert.True(frames >= 6 * 60, string.Create(CultureInfo.InvariantCulture, $"Expected one continuous timeline of at least 360 frames through the outage; encoded {frames}."));
        if (tone)
        {
            Assert.True(played >= 2, string.Create(CultureInfo.InvariantCulture, $"The page's play() must start the tone on its first load and again after the restart; it started {played} times."));
            AssertToneSilenceTone(services, recording);
        }
    }

    /// <summary>
    /// Decodes the recording offline and checks its audio: one audio track beside the video, presenting from movie time zero
    /// for the video's whole length, that carries exactly two 440 Hz tones of one second with silence between them for at
    /// least the outage's length.
    /// </summary>
    private static void AssertToneSilenceTone(ISystemServices services, string recording)
    {
        IReadOnlyList<Mp4Track> tracks = Mp4Track.Read(services.FileSystem.GetFileReader().ReadAllBytes(recording));
        services.Console.WriteLine("MP4 tracks: " + string.Join("; ", tracks));
        Mp4Track video = Assert.Single(tracks, track => string.Equals(track.Handler, "vide", StringComparison.Ordinal));
        Mp4Track audio = Assert.Single(tracks, track => string.Equals(track.Handler, "soun", StringComparison.Ordinal));
        Assert.False(audio.StartsWithEmptyEdit, "The audio track starts after the video: " + audio);
        Assert.True(Math.Abs(audio.DurationSeconds - video.DurationSeconds) <= 0.1, "The audio track does not cover the video: " + audio + " / " + video);

        float[] left = DecodeLeftChannel(recording, out int sampleRate);
        IReadOnlyList<ToneSegment> tones = ToneSegment.Find(left, sampleRate);
        services.Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Decoded {left.Length / (double)sampleRate:F2} s at {sampleRate} Hz; tones: {string.Join(", ", tones)}"));
        foreach (ToneSegment segment in tones)
        {
            IReadOnlyList<double> jumps = segment.Discontinuities(left, sampleRate, ToneHertz);
            services.Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Tone at {segment.StartSeconds:F3} s: {jumps.Count} discontinuities at {string.Join(", ", jumps.Take(40).Select(at => (at * 1000).ToString("F1", CultureInfo.InvariantCulture)))} ms from its start."));
        }

        Assert.True(left.Length >= video.DurationSeconds * sampleRate * 0.98, "The decoded audio is shorter than the video.");
        Assert.True(tones.Count == 2, "Expected the tone before the outage and the tone after the restart: " + string.Join(", ", tones));
        foreach (ToneSegment segment in tones)
        {
            Assert.InRange(segment.Hertz, ToneHertz - 20, ToneHertz + 20);
            Assert.InRange(segment.Seconds, ToneSeconds - 0.15, ToneSeconds + 0.15);
        }

        double silence = tones[1].StartSeconds - tones[0].EndSeconds;
        Assert.True(silence >= (RestartAt - OutageAt).TotalSeconds, string.Create(CultureInfo.InvariantCulture, $"The silence between the tones must span the outage ({(RestartAt - OutageAt).TotalSeconds:F1} s); it lasted {silence:F2} s."));
    }

    /// <summary>
    /// Decodes the recording's audio with AVFoundation's AVAudioFile, which the recording run already loaded, into the
    /// left channel's float samples at the track's rate. The Objective-C runtime and native memory owners make every native
    /// call; the samples are copied into a pinned managed array.
    /// </summary>
    private static float[] DecodeLeftChannel(string recording, out int sampleRate)
    {
        IObjectiveCRuntime runtime = ObjectiveCRuntime.Shared;
        nint fileClass = runtime.Class("AVAudioFile");
        Assert.True(fileClass != 0, "AVFAudio is not loaded; the recording run loads it with AVFoundation.");
        nint url = runtime.Call(runtime.Class("NSURL"), "fileURLWithPath:", runtime.NewString(recording));

        // A null error pointer: a failure returns nil, checked below.
        nint file = runtime.Send(runtime.Call(fileClass, "alloc"), runtime.Selector("initForReading:error:"), url, 0);
        Assert.True(file != 0, "AVAudioFile could not open the recording's audio track.");
        nint buffer = 0;
        try
        {
            nint format = runtime.Call(file, "processingFormat");
            long length = runtime.Call(file, "length");
            using (RetainedObject retainedFormat = runtime.Own(runtime.Call(format, "retain")))
            {
                sampleRate = (int)Math.Round(runtime.SendDouble(retainedFormat, runtime.Selector("sampleRate")));
            }

            buffer = runtime.Send(runtime.Call(runtime.Class("AVAudioPCMBuffer"), "alloc"), runtime.Selector("initWithPCMFormat:frameCapacity:"), format, (nint)length);
            Assert.True(buffer != 0, "AVAudioPCMBuffer could not hold the recording's audio.");
            _ = runtime.Send(file, runtime.Selector("readIntoBuffer:error:"), buffer, 0);
            int frames = (int)(runtime.Call(buffer, "frameLength") & 0xFFFFFFFF);
            Assert.True(frames > 0, "AVAudioFile decoded no audio frames.");
            nint[] channels = new nint[1];
            float[] samples = new float[frames];
            CopyFromNative(runtime.Call(buffer, "floatChannelData"), channels, IntPtr.Size);
            CopyFromNative(channels[0], samples, frames * sizeof(float));
            return samples;
        }
        finally
        {
            runtime.Release(buffer);
            runtime.Release(file);
        }
    }

    private static void CopyFromNative<T>(nint source, T[] destination, int bytes)
        where T : unmanaged
    {
        GCHandle pinned = GCHandle.Alloc(destination, GCHandleType.Pinned);
        try
        {
            NativeMemoryCopier.Shared.CopyRows(pinned.AddrOfPinnedObject(), bytes, source, bytes, bytes, 1);
        }
        finally
        {
            pinned.Free();
        }
    }

    /// <summary>
    /// Calls the page's play() with a user gesture on each load, through the debug port, until the run ends; a session the
    /// browser closes, as a navigation or the shutdown may, is attached again.
    /// </summary>
    /// <returns>The number of loads on which play() started the tone.</returns>
    private static async Task<int> PlayOnEachLoadAsync(TimeProvider clock, CancellationToken stop)
    {
        int plays = 0;
        while (!stop.IsCancellationRequested)
        {
            DevToolsSession? session = await TryAttachAsync(clock).ConfigureAwait(false);
            if (session is null)
            {
                continue;
            }

            using (session)
            {
                try
                {
                    while (!stop.IsCancellationRequested)
                    {
                        string state = await session.EvaluateAsync("typeof window.play === 'function' ? window.play() : 'loading'", TimeSpan.FromSeconds(10)).ConfigureAwait(false);
                        if (string.Equals(state, "\"running\"", StringComparison.Ordinal))
                        {
                            plays++;
                        }

                        await Task.Delay(TimeSpan.FromMilliseconds(50), clock, stop).ConfigureAwait(false);
                    }
                }
                catch (WebSocketException)
                {
                    // The browser closed the session; attach again while the run lasts.
                }
                catch (OperationCanceledException)
                {
                    // The run ended, or one evaluation outlasted its bound; the loop decides.
                }
            }
        }

        return plays;
    }

    /// <summary>Attaches to the page while the browser is up; null when it is not listening or lists no page within two seconds.</summary>
    private static async Task<DevToolsSession?> TryAttachAsync(TimeProvider clock)
    {
        try
        {
            return await DevToolsSession.AttachAsync(RecoveryAudioDebugPort, clock, IsPage, TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
        catch (HttpRequestException)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private static bool IsPage(JsonNode target) => string.Equals((string?)target["type"], "page", StringComparison.Ordinal);

    private static void AssertCompositor(ISystemServices services, FixtureBrowser browser, string directory)
    {
        using MacGpuWindow window = MacGpuWindow.Create(AppKitApplication.Create());
        FixtureChildProcess.Stage(services, "application and GPU window created");
        using (DesktopFrames frames = DesktopFrames.Create(window, RecordingPipeline.Create(), FrameStatistics.Create(), QuietStartup.Create(services.Clock), services.Clock))
        {
            // No page reports a slot here: the orb is drawn in the centred slot the None layout gives it.
            frames.OrbSlot = CenteredOrbSlot.In(window.PointSize);
            byte[] first = ReadRenderedFrame(window, frames, 0);
            byte[] second = ReadRenderedFrame(window, frames, 1);
            Assert.True(
                first.Where((value, index) => value != second[index]).Take(101).Count() > 100,
                "The native orb must change rendered pixels as its animation advances.");
            int center = ((window.RecordingHeight / 2 * window.RecordingWidth) + (window.RecordingWidth / 2)) * 4;
            Assert.False(
                first.AsSpan(center, 3).SequenceEqual(first.AsSpan(0, 3)),
                "The center of the rendered orb must differ from the background.");
            FixtureChildProcess.Stage(services, "native frames rendered");
            AssertBrowserContent(services, browser.Chromium, window, frames, directory);
            services.Console.WriteLine($"Native rendered content: {window.RecordingWidth}x{window.RecordingHeight}.");
        }
    }

    private static void AssertBrowserContent(ISystemServices services, IChromiumHost chromium, MacGpuWindow window, DesktopFrames frames, string directory)
    {
        const string html = "<html><body style='margin:0;background:transparent'><button onclick=\"this.style.background='lime'\" style='border:0;background:red;width:150px;height:80px'>Click</button></body></html>";
        FixtureChildProcess.Stage(services, "browser create");

        // The page plays nothing, so this browser keeps Chromium's own audio output: no mixer, no redirection.
        IPlatformBrowser browser = MacChromiumHost.CreateBrowser(chromium);
        var frameStats = new FrameLog();
        IPlatformBrowserFrameSink sink = RecordingFrameSink.Create(
            frameStats,
            (scoped in BrowserGpuBuffer buffer, int format, int width, int height, int visibleX, int visibleY, int visibleWidth, int visibleHeight, bool popup) =>
            {
                if (DesktopFrames.TryVisible(width, height, visibleX, visibleY, visibleWidth, visibleHeight, out SkiaSharp.SKRect visible))
                {
                    frames.Import(popup ? BrowserLayer.Popup : BrowserLayer.Page, in buffer, format, width, height, visible);
                }
            },
            frames.Popup);
        string cache = Path.Combine(directory, "browser-" + services.Random.NewGuid().ToString("N"));
        try
        {
            browser.Start(new Uri("data:text/html," + Uri.EscapeDataString(html)), MacGpuWindow.Width, MacGpuWindow.Height, sink, (IPlatformBrowserAudioSink)DesktopRun.Create(new MacDesktopHost(MacOS.Posix.PosixSystem.Create())), cache, 0);
            FixtureChildProcess.Stage(services, "browser started");
            WaitForColor(services, browser, window, frames, frameStats, red: true);
            FixtureChildProcess.Stage(services, "browser content rendered");
            Assert.True(browser.IsReady);
            browser.MouseMove(40, 40, false);
            browser.MouseClick(40, 40, 0, false, 1);
            browser.MouseClick(40, 40, 0, true, 1);
            WaitForColor(services, browser, window, frames, frameStats, red: false);
        }
        finally
        {
            browser.RequestClose();
            long start = services.Clock.GetTimestamp();
            while (!browser.IsClosed && services.Clock.GetElapsedTime(start).TotalSeconds < 10)
            {
                browser.Pump();
                Task.Delay(TimeSpan.FromMilliseconds(5), services.Clock).GetAwaiter().GetResult();
            }

            Assert.True(browser.IsClosed, "CEF must complete browser closure before shutdown.");
            browser.Shutdown();
        }
    }

    private static void WaitForColor(ISystemServices services, IPlatformBrowser browser, MacGpuWindow window, DesktopFrames frames, FrameLog frameStats, bool red)
    {
        long start = services.Clock.GetTimestamp();
        int bestMatches = 0;
        bool sawFrame = false;
        bool sawReady = false;
        while (services.Clock.GetElapsedTime(start).TotalSeconds < 15)
        {
            browser.PumpAndBeginFrame();
            if (!sawFrame && frameStats.Frames > 0)
            {
                sawFrame = true;
                FixtureChildProcess.Stage(services, $"{(red ? "red" : "green")} wait: accelerated frame seen, {frameStats.Frames} so far, last {frameStats.LastWidth}x{frameStats.LastHeight}");
            }

            if (!sawReady && browser.IsReady)
            {
                sawReady = true;
                FixtureChildProcess.Stage(services, $"{(red ? "red" : "green")} wait: page ready");
            }

            byte[] pixels = ReadRenderedFrame(window, frames, 1);
            int matches = 0;
            for (int index = 0; index < pixels.Length; index += 4)
            {
                if (pixels[index] < 35 && pixels[index + (red ? 2 : 1)] > 220 && pixels[index + (red ? 1 : 2)] < 35)
                {
                    matches++;
                }
            }

            bestMatches = Math.Max(bestMatches, matches);
            if (matches > 500)
            {
                return;
            }

            Task.Delay(TimeSpan.FromMilliseconds(5), services.Clock).GetAwaiter().GetResult();
        }

        Assert.Fail((red ? "The composed browser button never became red." : "Clicking the browser button did not render green pixels.")
            + $" Accelerated frames received: {frameStats.Frames} (last {frameStats.LastWidth}x{frameStats.LastHeight}, format {frameStats.LastFormat}, popup {frameStats.LastPopup}); page ready: {browser.IsReady}; most matching pixels in one read: {bestMatches}.");
    }

    private static byte[] ReadRenderedFrame(MacGpuWindow window, DesktopFrames frames, double seconds)
    {
        int stride = checked(window.RecordingWidth * 4);
        byte[] pixels = new byte[checked(stride * window.RecordingHeight)];
        GCHandle storage = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try
        {
            using (window.BeginIteration())
            {
                frames.Present(seconds);
                window.ReadFrame(storage.AddrOfPinnedObject(), stride);
            }

            return pixels;
        }
        finally
        {
            storage.Free();
        }
    }

    /// <summary>The browser host a fixture child runs, and the desktop host over it.</summary>
    /// <param name="Chromium">The browser host.</param>
    /// <param name="CreateDesktopHost">Creates the desktop host over <paramref name="Chromium"/>, its browser mixer playing through the given output or, for null, the default output device.</param>
    private sealed record FixtureBrowser(IChromiumHost Chromium, Func<Func<CoreAudioCycle, IMixerOutput>?, IDesktopHost> CreateDesktopHost)
    {
        /// <summary>The product's browser host, with the product's check for Chromium's Metal renderer.</summary>
        /// <returns>The fixture's browser.</returns>
        internal static FixtureBrowser Product() =>
            new(MacChromiumHost.CreateHost(), output => output is null ? new MacDesktopHost(MacOS.Posix.PosixSystem.Create()) : new MacDesktopHost(MacOS.Posix.PosixSystem.Create(), output));

        /// <summary>
        /// The product's browser host on SwiftShader. SwiftShader renders on the CPU, so the product's check for Chromium's
        /// Metal renderer does not apply to it.
        /// </summary>
        /// <returns>The fixture's browser.</returns>
        internal static FixtureBrowser Software()
        {
            var chromium = new SoftwareGraphicsChromiumHost(MacChromiumHost.CreateHost(), SoftwareGraphicsChromiumHost.SwiftShader);
            return new(chromium, output => new MacDesktopHost(chromium, static () => { }, output));
        }
    }
}
