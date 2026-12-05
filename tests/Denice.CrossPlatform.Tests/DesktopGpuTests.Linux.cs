// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using Denice.Abstractions.Contracts;
using Denice.CrossPlatform.Failures;
using Denice.CrossPlatform.Linux.Browser;
using Denice.CrossPlatform.Linux.Desktop;
using Denice.CrossPlatform.Linux.Posix;
using Denice.CrossPlatform.Linux.Recording;
using Denice.Desktop;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;
using Denice.Desktop.Frames;
using Denice.Desktop.Recording;
using Denice.Engine;
using Denice.TestHelpers;
using SkiaSharp;
using Xunit;
using Xunit.Abstractions;

namespace Denice.CrossPlatform.Tests;

/// <summary>Explicitly selected Linux hardware tests preceding browser and recording integration.</summary>
[Collection(CefFixtures.Name)]
public sealed partial class DesktopGpuTests
{
    /// <summary>
    /// Every CEF start on an NVIDIA GPU under X11 reaches ANGLE's GetNvidiaDriverVersionWithXNVCtrl: libcef allocates the
    /// driver-version string with its own internal malloc, and the system libX11's XFree releases it with glibc's free.
    /// glibc aborts with "free(): invalid pointer" when the bytes before it fail its checks (GPU run 46531037844) and
    /// otherwise accepts the foreign pointer silently. The fixtures that start CEF carry it.
    /// </summary>
    private const string CefXFreeAllocatorMismatch = "cef#4384 XFree allocator mismatch https://github.com/chromiumembedded/cef/issues/4384";

    /// <summary>glibc's abort message for <see cref="CefXFreeAllocatorMismatch"/>, as the fixture's own output carries it.</summary>
    private const string CefXFreeAbort = "free(): invalid pointer";

    private const string CefImportScenario = "cef-import";
    private const string DesktopRecordingScenario = "desktop-recording";

    /// <summary>The browser-audio scenario, which runs the product's host on SwiftShader (<see cref="SoftwareGraphicsChromiumHost"/>).</summary>
    private const string SoftwareBrowserAudioScenario = "software-browser-audio";

    /// <summary>
    /// The browser-audio page: a click plays a 0.4 s 440 Hz tone through an AudioContext, which Chromium opens as a
    /// PulseAudio playback stream that DENICE redirects into the browser mixer.
    /// </summary>
    private const string TonePage = "<html><body style='margin:0'><button style='width:150px;height:80px' onclick='tone(440)'>Audio</button><script>"
        + "function tone(f){const c=new AudioContext({sampleRate:48000});const o=c.createOscillator();const g=c.createGain();g.gain.value=0.25;o.frequency.value=f;o.connect(g).connect(c.destination);o.start();o.stop(c.currentTime+0.4);o.onended=()=>setTimeout(()=>c.close(),200);}"
        + "</script></body></html>";

    /// <summary>The local debugging port the recording scenario uses to start the page's ramps with a user gesture.</summary>
    private const int RecordingDebugPort = 9225;

    /// <summary>
    /// The recording scenario's duration from the first application page: the rest of the boot show (4.5 s from the first
    /// frame), then the ramps, which start after it and take 3.5 s.
    /// </summary>
    private const double RecordingSeconds = 10;

    /// <summary>The page's time from the lead ramp's start to the after-silence ramp's start: 0.4 s of ramp, then 2 s of silence.</summary>
    private const double LeadToAfterSeconds = 2.4;

    /// <summary>The page's time from the after-silence ramp's start to the tail ramp's start.</summary>
    private const double AfterToTailSeconds = 0.7;

    /// <summary>
    /// The recording scenario's page, in the proof page's ramp style (AudioProofPage): left-channel ramps of 19200 samples,
    /// 0.5 × (i + 1) / 19200. Chromium's autoplay policy keeps an AudioContext suspended until a user gesture, so the page
    /// waits for play(), which the scenario calls with a gesture through the debug port as soon as the page loads. play()
    /// schedules on one context, sample-exactly: the lead 0.1 s later, 2 s of silence after it, the after-silence ramp, and
    /// the tail ending 3.6 s after play(), before the recording's 5 s from the first page end.
    /// </summary>
    private const string RampPage = "<html><body style='margin:0;background:transparent'><button style='background:red;width:150px;height:80px'>Recording fixture</button>"
        + "<script>window.play=()=>{if(window.played)return 'already';window.played=true;const c=new AudioContext({sampleRate:48000});"
        + "const N=19200,b=c.createBuffer(2,N,48000),d=b.getChannelData(0);for(let i=0;i<N;i++)d[i]=0.5*(i+1)/N;"
        + "return c.resume().then(()=>{const t=c.currentTime+0.1;for(const o of [0,2.4,3.1]){const s=c.createBufferSource();s.buffer=b;"
        + "s.connect(c.destination);s.start(t+o);}return c.state;});};</script></body></html>";

    private const string ProcessInformationRoot = "/proc";

    private readonly ITestOutputHelper _output;

    /// <summary>Initializes a new instance of the <see cref="DesktopGpuTests"/> class.</summary>
    /// <param name="output">The hardware evidence log.</param>
    public DesktopGpuTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    [Trait("Category", "GpuHardware")]
    public void HardwareWindowRendersDistinctFramebuffersAndPresents()
    {
        using var graphics = LinuxGpuContext.Create(OrbScene.Width, OrbScene.Height, CallbackFailures.Create());
        graphics.Window.Pump();
        using (OrbScene scene = OrbScene.Create((width, height) => graphics.Egl.CreateSurface(width, height) ?? throw new InvalidOperationException("Skia could not allocate the orb's particle sprite.")))
        using (SKBitmap first = DrawFrame(graphics, scene, 0))
        using (SKBitmap second = DrawFrame(graphics, scene, 5))
        {
            Assert.False(first.Bytes.AsSpan().SequenceEqual(second.Bytes));
            _output.WriteLine("GL renderer: " + graphics.Renderer);
            _output.WriteLine("EGL extensions: " + graphics.Extensions);
            _output.WriteLine("EGL client version: " + graphics.EglClientVersion);
            _output.WriteLine("EGL client extensions: " + graphics.EglClientExtensions);
            _output.WriteLine("Distinct GPU framebuffers and successful EGL presentation calls; displayed scanout, CEF import, audio and encoding were not tested.");
        }

        graphics.Dispose();
        Assert.False(graphics.CleanupFailed);
    }

    [Fact]
    [Trait("Category", "GpuHardware")]
    public void RecordingDestinationCreatesExclusivelyAndPreservesExistingBytes()
    {
        ISystemServices services = SystemServicesBuilder.Real().Build();
        string directory = services.FileSystem.GetDirectoryWriter().CreateTempSubdirectory("denice-linux-recording-");
        try
        {
            string existing = Path.Combine(directory, "existing.mp4");
            services.FileSystem.GetFileWriter().WriteAllText(existing, "existing recording");
            Assert.Throws<IOException>(() => LinuxPosixVariant.CreateRecordingFile(existing));
            Assert.Equal("existing recording", services.FileSystem.GetFileReader().ReadAllText(existing));
            string created = Path.Combine(directory, "new.mp4");
            using (var handle = LinuxPosixVariant.CreateRecordingFile(created))
            {
                Assert.False(handle.IsInvalid);
                Assert.Throws<IOException>(() => LinuxPosixVariant.CreateRecordingFile(created));
            }

            Assert.Empty(services.FileSystem.GetFileReader().ReadAllBytes(created));
            string missingParent = Path.Combine(directory, "missing", "output.mp4");
            Assert.Throws<IOException>(() => LinuxPosixVariant.CreateRecordingFile(missingParent));
            Assert.False(services.FileSystem.GetFileReader().Exists(missingParent));
        }
        finally
        {
            services.FileSystem.GetDirectoryWriter().DeleteDirectory(directory, true);
        }
    }

    [Fact]
    [Trait("Category", "GpuHardware")]
    public void HardwareEncoderFinalizesGpuFramesWithOriginalTimestamps()
    {
        ISystemServices services = SystemServicesBuilder.Real().Build();
        string baseDirectory = services.Environment.GetBaseDirectory();
        string directory = Path.Combine(baseDirectory, "hardware-fixture-output");
        services.FileSystem.GetDirectoryWriter().CreateDirectory(directory);
        string path = Path.Combine(directory, "linux-hardware.mp4");
        _output.WriteLine("Retained hardware encoder artifact: " + path);
        using var graphics = LinuxGpuContext.Create(256, 256, CallbackFailures.Create());
        using var texture = LinuxOwnedTexture.Create(graphics, 256, 256);

        // The recording runs through the shared pipeline on this test's thread, at 50 frames per second so each frame
        // lasts 0.02 seconds, and no frame is submitted before its slot, as the desktop's frame clock paces it. Each
        // captured frame also waits for the pipeline's readiness, which keeps the silent audio track moving: mp4mux takes
        // video only as far as the audio reaches. The 0.4-second gap before frame 30 is filled with held copies of frame
        // 29, at most eight per submission while the encoder is ready, so captures are dropped behind them until the held
        // copies catch up.
        RecordingPipeline pipeline = RecordingPipeline.Create();
        _ = pipeline.Start(services.Clock, () => LinuxVideoEncoder.Create(graphics, baseDirectory, path, 256, 256, () => texture), _ => { }, framesPerSecond: 50);
        long started = services.Clock.GetTimestamp();
        for (int frame = 0; frame < 60; frame++)
        {
            DrawRecordingPattern(texture.Surface.Canvas, frame >= 30);
            long frameIndex = 100 + frame + (frame >= 30 ? 20 : 0);
            TimeSpan slot = TimeSpan.FromSeconds((frameIndex - 100) / 50d);
            while (!pipeline.IsReadyForFrame() || services.Clock.GetElapsedTime(started) < slot)
            {
                Assert.True(services.Clock.GetElapsedTime(started) < TimeSpan.FromSeconds(30), "GPU encoder did not become ready within 30 seconds.");
                graphics.Window.Pump();
                Thread.Yield();
            }

            pipeline.RecordFrame(frameIndex);
        }

        pipeline.StopIntake();
        pipeline.Finish();
        _output.WriteLine("Hardware H.264 encoder: " + pipeline.EncoderName);
        _output.WriteLine($"Captured {pipeline.AcceptedFrames} of 60 GPU frames and encoded {pipeline.EncodedFrames}, dropped {pipeline.DroppedFrames}: PTS 2.00 through 2.58 seconds, then 3.00 through 3.58 seconds, the gap between held copies of frame 29; duration 0.02 seconds each. Quadrants switch at frame 30. The AAC track is silence from 0 to 3.60 seconds. MP4 decode must verify the retained artifact separately.");
        RecordingAssert.NoError(pipeline.RecordingError);
        Assert.Equal(80, pipeline.EncodedFrames);
        Assert.InRange(pipeline.AcceptedFrames, 31, 60);
        Assert.False(string.IsNullOrEmpty(pipeline.EncoderName));

        Assert.False(texture.IsRetained);
        Assert.NotEmpty(services.FileSystem.GetFileReader().ReadAllBytes(path));
    }

    /// <summary>
    /// The browser-audio fixture with Chromium rendering through SwiftShader (<see cref="SoftwareGraphicsChromiumHost"/>), for
    /// the hosted Linux legs, which have no GPU. The CEF frame import and the desktop runs stay GpuHardware: on these legs
    /// Chromium paints no accelerated frame ("Can't create buffer -- gbm device is missing", Xvfb has no DRI3), and the
    /// desktop window refuses Mesa's llvmpipe ("The EGL display supplied no identifiable hardware renderer"), CI 46474160528.
    /// </summary>
    /// <returns>The fixture run.</returns>
    [Fact]
    [Trait("Category", "SoftwareGraphics")]
    public async Task RedirectedBrowserAudioReachesTheMixerWithSoftwareGraphics()
    {
        ISystemServices services = SystemServicesBuilder.Real().Build();
        string directory = Path.Combine(services.Environment.GetBaseDirectory(), "software-fixture-output", SoftwareBrowserAudioScenario);
        int exitCode = await FixtureChildProcess.RunAsync(services, _output, SoftwareBrowserAudioScenario, directory, [], (processId, artifacts) => CaptureThreadStatesAsync(services, processId, artifacts));
        Assert.Equal(0, exitCode);
    }

    [Fact]
    [Trait("Category", "GpuHardware")]
    [Trait(TestStability.Trait, TestStability.Unstable)]
    [Trait(TestStability.CauseTrait, CefXFreeAllocatorMismatch)]
    [Trait(TestStability.SignatureTrait, CefXFreeAbort)]
    public async Task CefDmaBufFramesImportThroughLinuxSharedFrameAndKeepTheirColors()
    {
        // CEF must run on the main application thread, so the scenario runs in a bounded child of this executable.
        ISystemServices services = SystemServicesBuilder.Real().Build();
        string directory = Path.Combine(services.Environment.GetBaseDirectory(), "hardware-fixture-output");
        int exitCode = await FixtureChildProcess.RunAsync(services, _output, CefImportScenario, directory, [], (processId, artifacts) => CaptureThreadStatesAsync(services, processId, artifacts));
        Assert.Equal(0, exitCode);
    }

    [Fact]
    [Trait("Category", "GpuHardware")]
    public void ADesktopRecordingThatCannotStart_EndsBeforeTheBrowserStarts_AndKeepsTheExistingFile()
    {
        // No CEF frame is involved: the recorder (GStreamer, CUDA and the hardware encoder) is created before the mixer and
        // the browser start, and the existing destination refuses it. CEF is never loaded, so this runs in-process.
        ISystemServices services = SystemServicesBuilder.Real().Build();
        string output = Path.Combine(services.Environment.GetBaseDirectory(), "hardware-fixture-output");
        services.FileSystem.GetDirectoryWriter().CreateDirectory(output);
        string existing = Path.Combine(output, "desktop-recording-existing.mp4");
        services.FileSystem.GetFileWriter().WriteAllText(existing, "existing recording");
        using var refusedOutput = new FakeMixerOutput();
        using BrowserMixer refusedMixer = BrowserMixer.Create((_, _) => refusedOutput);
        IPlatformDesktop refused = DesktopRun.Create(LinuxDesktopHost.Create(services.Environment.GetBaseDirectory(), refusedMixer));

        Assert.Throws<IOException>(() => refused.Run(FixedApplicationSession.Create(new Uri("http://127.0.0.1/")), QuietStartup.Create(services.Clock), existing, 1, RunControl.Create(), services.Clock, Path.Combine(output, "desktop-recording-refused-cache"), 0, TimeSpan.FromSeconds(10)));

        Assert.Equal("existing recording", services.FileSystem.GetFileReader().ReadAllText(existing));
        Assert.Equal(0, refusedOutput.Cycles);
        Assert.Contains("Rendered 0 frames;", refused.LastFrameStatistics, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Category", "GpuHardware")]
    [Trait(TestStability.Trait, TestStability.Unstable)]
    [Trait(TestStability.CauseTrait, CefXFreeAllocatorMismatch)]
    [Trait(TestStability.SignatureTrait, CefXFreeAbort)]
    public async Task DesktopRecordingCarriesVideoAndBrowserAudioFromTheFirstSample()
    {
        // The desktop's CEF runs on the main application thread, so the scenario runs in a bounded child of this executable.
        ISystemServices services = SystemServicesBuilder.Real().Build();
        string directory = Path.Combine(services.Environment.GetBaseDirectory(), "hardware-fixture-output");
        int exitCode = await FixtureChildProcess.RunAsync(services, _output, DesktopRecordingScenario, directory, [], (processId, artifacts) => CaptureThreadStatesAsync(services, processId, artifacts));
        Assert.Equal(0, exitCode);
    }

    /// <summary>Runs only the selected CEF fixture, on the OS main thread.</summary>
    private static int Main(string[] args)
    {
        ISystemServices services = SystemServicesBuilder.Real().Build();
        if (args is [TestStability.UnstableTestsListing])
        {
            WriteUnstableTests(services);
            return 0;
        }

        FixtureChildProcess.Begin(services);
        Action<ISystemServices, string>? scenario = args.Length != 2 ? null : args[0] switch
        {
            CefImportScenario => AssertCefImport,
            DesktopRecordingScenario => AssertDesktopRecording,
            SpeechRecoveryScenario => AssertSpeechRecovery,
            SoftwareBrowserAudioScenario => AssertSoftwareBrowserAudio,
            ScreenSlice.Scenario => AssertScreen,
            DiagnosticsSlice.Scenario => AssertDiagnostics,
            _ => null,
        };
        if (scenario is null)
        {
            return 2;
        }

        FixtureChildProcess.Stage(services, "start " + args[0]);
        scenario(services, args[1]);

        services.Console.WriteLine("Native fixture completed: " + args[0]);
        return 0;
    }

    /// <summary>Writes each <see cref="TestStability.Unstable"/> test of this class with its cause and signature, read from the tests' own traits.</summary>
    private static void WriteUnstableTests(ISystemServices services)
    {
        foreach (System.Reflection.MethodInfo method in typeof(DesktopGpuTests).GetMethods())
        {
            Dictionary<string, string> traits = method.GetCustomAttributesData()
                .Where(attribute => attribute.AttributeType == typeof(TraitAttribute))
                .ToDictionary(attribute => (string)attribute.ConstructorArguments[0].Value!, attribute => (string)attribute.ConstructorArguments[1].Value!, StringComparer.Ordinal);
            if (traits.TryGetValue(TestStability.Trait, out string? stability) && string.Equals(stability, TestStability.Unstable, StringComparison.Ordinal))
            {
                services.Console.WriteLine(method.DeclaringType!.FullName + "." + method.Name + "\t" + traits[TestStability.CauseTrait] + "\t" + traits[TestStability.SignatureTrait]);
            }
        }
    }

    private static void AssertCefImport(ISystemServices services, string output)
    {
        // Real CEF offscreen with shared textures: every accelerated frame goes through the published LinuxSharedFrame
        // import (DMA-BUF to EGLImage to an owned GLES texture), and the imported pixels are read back and checked.
        const string html = "<html><body style='margin:0;background:#000'><button onclick=\"this.style.background='lime'\" style='border:0;background:red;width:150px;height:80px'>Click</button></body></html>";
        using var graphics = LinuxGpuContext.Create(OrbScene.Width, OrbScene.Height, CallbackFailures.Create());
        using var importer = LinuxSharedFrame.Create(graphics);
        var stats = new ImportStats();
        FixtureChildProcess.Stage(services, "browser create");
        IPlatformBrowser browser = LinuxChromiumHost.CreateBrowser();
        try
        {
            browser.Start(new Uri("data:text/html," + Uri.EscapeDataString(html)), OrbScene.Width, OrbScene.Height, ImportingFrameSink.Create(services, importer, stats), DelegatingAudioSink.Silent(), Path.Combine(output, "cef-import-cache"), 0);
            FixtureChildProcess.Stage(services, "browser started");
            WaitForImportedColor(services, graphics, browser, importer, stats, red: true, Path.Combine(output, "cef-import-red.png"));
            FixtureChildProcess.Stage(services, "red button imported");
            Assert.True(browser.IsReady);
            browser.MouseMove(40, 40, false);
            browser.MouseClick(40, 40, 0, false, 1);
            browser.MouseClick(40, 40, 0, true, 1);
            WaitForImportedColor(services, graphics, browser, importer, stats, red: false, Path.Combine(output, "cef-import-green.png"));
            services.Console.WriteLine($"CEF DMA-BUF frames imported through LinuxSharedFrame: {stats.Imports}; last coded size {stats.LastWidth}x{stats.LastHeight}, CEF format {stats.LastFormat}, planes {stats.LastPlanes}, modifier 0x{stats.LastModifier:x}.");
            services.Console.WriteLine("Imported pixels read back: the page's red button, then green after a click. Displayed scanout, audio and encoding of browser frames were not tested.");
        }
        finally
        {
            CloseBrowser(services, graphics, browser);
        }

        Assert.Null(stats.Failure);
    }

    /// <summary>
    /// Real CEF on SwiftShader with the Linux browser-audio redirection: a click on the page plays a tone, which Chromium
    /// opens as a PulseAudio stream; it must reach the browser mixer, whose output pulls it like a device without reaching
    /// one, and the browser's audio sink. CEF shutdown must leave no redirected stream open, which the browser reports as a
    /// mixer failure. No accelerated frame arrives on a host without a GBM device, so the click waits for the loaded page.
    /// </summary>
    private static void AssertSoftwareBrowserAudio(ISystemServices services, string output)
    {
        TimeProvider clock = services.Clock;
        using var speakers = new FakeMixerOutput();
        using BrowserMixer mixer = BrowserMixer.Create((_, _) => speakers);
        mixer.Start(clock);
        var log = new MixerHarness.SinkLog();
        IPlatformBrowser browser = LinuxChromiumHost.CreateBrowser(new SoftwareGraphicsChromiumHost(LinuxChromiumHost.CreateHost(), SoftwareGraphicsChromiumHost.SwiftShader), mixer, NoPageSpeech.Instance);
        var frames = new FrameLog();
        Action pump = browser.PumpAndBeginFrame;
        try
        {
            browser.Start(new Uri("data:text/html," + Uri.EscapeDataString(TonePage)), 400, 200, RecordingFrameSink.Create(frames), MixerHarness.LoggingSink.Create(log), Path.Combine(output, "browser-audio-cache"), 0);
            FixtureChildProcess.Stage(services, "browser started with the audio redirection installed");
            BrowserAudioScenario.ClickUntilTone(browser, pump, clock, () => browser.IsReady, log, stage => FixtureChildProcess.Stage(services, stage));
        }
        finally
        {
            BrowserAudioScenario.Close(browser, pump, clock);
        }

        IReadOnlyList<MixerHarness.SinkLog.Tone> tones = log.Tones();
        FixtureChildProcess.Stage(services, $"tones heard by the mixer: {string.Join(", ", tones.Select(tone => tone.Hertz.ToString("F0", CultureInfo.InvariantCulture) + " Hz"))}; mixer output cycles {speakers.Cycles}; accelerated frames {frames.Frames}");
        Assert.NotEmpty(tones);
        Assert.InRange(tones[0].Hertz, 400, 480);
        BrowserAudioScenario.AssertEndedCleanly(log, mixer.Core);
    }

    /// <summary>
    /// The Linux desktop's --record path end to end on the GPU: the compositor's frames go through the hardware encoder and
    /// the browser mixer's drained audio, what the device output plays, goes to the same MP4's audio track. The mixer plays
    /// through a device-free test output, so the runner needs no sound device. The page plays a lead ramp, 2 s of silence,
    /// an after-silence ramp and a tail ramp; the decoded AAC track must carry all three, complete, at the page's spacing,
    /// with silence between (<see cref="LossyRampAnalysis"/>).
    /// </summary>
    private static void AssertDesktopRecording(ISystemServices services, string output)
    {
        string recording = Path.Combine(output, "linux-desktop-recording.mp4");
        using var speakers = new FakeMixerOutput();
        using BrowserMixer mixer = BrowserMixer.Create((_, _) => speakers);
        var host = new WindowSizeHost(LinuxDesktopHost.Create(services.Environment.GetBaseDirectory(), mixer));
        IPlatformDesktop desktop = DesktopRun.Create(host);

        // The ramps start once the boot show has finished and its sound has played out, and the track is measured from
        // there: the show's sound plays before it, and the ramps after it.
        TimeProvider clock = services.Clock;
        long zero = clock.GetTimestamp();
        var startupLines = new ConcurrentQueue<string>();
        var showFinished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        IStartupTimeline startup = StartupTimeline.Create(clock, zero, startupLines.Enqueue, () => showFinished.TrySetResult());
        Task<double> bootShowOver = Task.Run(async () =>
        {
            await WaitForBootShowAsync(clock, () => BootShowOver(showFinished.Task, mixer.Core)).ConfigureAwait(false);
            return clock.GetElapsedTime(zero).TotalMilliseconds;
        });
        Task<string> ramps = Task.Run(async () =>
        {
            _ = await bootShowOver.ConfigureAwait(false);
            return await StartRampsAsync(clock).ConfigureAwait(false);
        });
        FixtureChildProcess.Stage(services, "recording run");
        int exit = desktop.Run(FixedApplicationSession.Create(new Uri("data:text/html," + Uri.EscapeDataString(RampPage))), startup, recording, RecordingSeconds, RunControl.Create(), services.Clock, Path.Combine(output, "desktop-recording-cache"), RecordingDebugPort, TimeSpan.FromSeconds(10));
        services.Console.WriteLine(desktop.LastFrameStatistics);
        services.Console.WriteLine("Recording artifact: " + recording);
        Assert.Equal(0, exit);
        RecordingAssert.NoError(desktop.LastRecordingError);
        Assert.Null(desktop.LastAudioError);
        Assert.True(ramps.IsCompleted, "The page's ramps were not started during the recording.");
        Assert.Equal("\"running\"", ramps.GetAwaiter().GetResult());

        IReadOnlyList<Mp4Track> tracks = Mp4Track.Read(services.FileSystem.GetFileReader().ReadAllBytes(recording));
        services.Console.WriteLine("MP4 tracks: " + string.Join("; ", tracks));
        Mp4Track video = Assert.Single(tracks, track => string.Equals(track.Handler, "vide", StringComparison.Ordinal));
        Mp4Track audio = Assert.Single(tracks, track => string.Equals(track.Handler, "soun", StringComparison.Ordinal));
        Assert.Equal(2, tracks.Count);

        // The audio track presents from movie time zero, with no empty edit before it; a media start within one AAC frame
        // is the encoder's priming, the only priming allowed.
        Assert.False(audio.StartsWithEmptyEdit, "The audio track starts after the video: " + audio);
        Assert.InRange(audio.FirstMediaSeconds, 0, 0.05);
        Assert.False(video.StartsWithEmptyEdit, "The video track starts after the audio: " + video);
        Assert.True(video.DurationSeconds >= RecordingSeconds - 0.5, "The recording is shorter than its duration: " + video);

        // The recording is the presented frame at the window's real pixel size (the window opens maximized; the window
        // manager decides that size), made even for the encoder.
        SKSizeI window = EncoderSize.Even(host.RecordedWindowSize ?? throw new InvalidOperationException("The run created no recording encoder."));
        Assert.True(video.Width == window.Width && video.Height == window.Height, "The recording is not at the window's pixel size " + window + ": " + video);
        Assert.True(Math.Abs(audio.DurationSeconds - video.DurationSeconds) <= 0.1, "The audio track does not cover the video: " + audio + " / " + video);

        AssertRampsAfterTheBootShow(services, recording, StartupEventMilliseconds(startupLines, "first-frame"), bootShowOver.GetAwaiter().GetResult());
        services.Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Speaker cycles with sound: {speakers.AudibleCycles} of {speakers.Cycles}. The decoded AAC track carries the lead, after-silence and tail ramps complete, within RMS {LossyRampAnalysis.RmsBound} and ±{LossyRampAnalysis.OnsetTolerance} samples of the page's spacing, with silence between."));
    }

    /// <summary>
    /// The recorded audio itself, decoded: after the boot show and its sound, the ramps must be complete, in place and
    /// separated by silence. The recording starts at the first frame; the track is measured from the boot show's end there,
    /// two AAC frames later so the encoder's priming cannot carry the show's last samples past the cut.
    /// </summary>
    private static void AssertRampsAfterTheBootShow(ISystemServices services, string recording, double firstFrameMs, double bootShowOverMs)
    {
        float[] left = new LinuxRecordingDecoder(services.FileSystem.GetFileReader(), services.Clock).DecodeLeftChannel(recording);
        foreach (LossyRampAnalysis.Segment segment in LossyRampAnalysis.Find(left))
        {
            services.Console.WriteLine("Recorded ramp: " + segment);
        }

        int from = (int)Math.Round((bootShowOverMs - firstFrameMs) * 48) + (2 * LossyRampAnalysis.AacFrame);
        services.Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"The ramps are measured from {from / 48000.0:F3} s, after the boot show and its sound."));
        Assert.InRange(from, 0, left.Length);
        List<string> failures = LossyRampAnalysis.CheckLeadGapAfterTail(left[from..], LeadToAfterSeconds, AfterToTailSeconds);
        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }

    /// <summary>Calls the page's play() with a user gesture through the debug port, retrying until the page has loaded.</summary>
    private static async Task<string> StartRampsAsync(TimeProvider clock)
    {
        using DevToolsSession session = await DevToolsSession.AttachAsync(RecordingDebugPort, clock).ConfigureAwait(false);
        long started = clock.GetTimestamp();
        while (true)
        {
            string state = await session.EvaluateAsync("typeof window.play === 'function' ? window.play() : 'loading'", TimeSpan.FromSeconds(10)).ConfigureAwait(false);
            if (!string.Equals(state, "\"loading\"", StringComparison.Ordinal) || clock.GetElapsedTime(started) > TimeSpan.FromSeconds(20))
            {
                return state;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(50), clock).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Whether the boot show is over for a fixture that measures the mix: the show has finished (the start timeline's
    /// show-finished) and the mixer has played every frame of the show's sound, which can outlast the show by a few frames.
    /// </summary>
    private static double StartupEventMilliseconds(IEnumerable<string> lines, string name)
    {
        string prefix = "startup event=" + name + " ms=";
        string line = lines.FirstOrDefault(item => item.StartsWith(prefix, StringComparison.Ordinal)) ?? throw new InvalidOperationException("The start timeline has no " + name + " event.");
        return double.Parse(line[prefix.Length..], CultureInfo.InvariantCulture);
    }

    private static bool BootShowOver(Task showFinished, MixerCore mixer) => showFinished.IsCompletedSuccessfully && mixer.HostSoundsPlayed;

    /// <summary>Waits until the boot show is over (<see cref="BootShowOver"/>), checking every 10 ms for at most 30 s.</summary>
    private static async Task WaitForBootShowAsync(TimeProvider clock, Func<bool> bootShowOver)
    {
        long started = clock.GetTimestamp();
        while (!bootShowOver())
        {
            if (clock.GetElapsedTime(started) > TimeSpan.FromSeconds(30))
            {
                throw new TimeoutException("The boot show did not finish within 30 s.");
            }

            await Task.Delay(TimeSpan.FromMilliseconds(10), clock).ConfigureAwait(false);
        }
    }

    /// <summary>Records every thread of the timed-out child (its <c>/proc/&lt;pid&gt;/task/*/stat</c> line: name, state and
    /// CPU times) before it is killed. Best effort: it never throws, and a failure is written into the report.</summary>
    private static async Task CaptureThreadStatesAsync(ISystemServices services, int processId, string directory)
    {
        var report = new StringBuilder();
        try
        {
            string tasks = Path.Combine(ProcessInformationRoot, processId.ToString(CultureInfo.InvariantCulture), "task");
            foreach (string task in services.FileSystem.GetDirectoryReader().EnumerateChildren(tasks).Select(child => child.FullPath).Order(StringComparer.Ordinal))
            {
                try
                {
                    _ = report.Append(await services.FileSystem.GetFileReader().ReadAllTextAsync(Path.Combine(task, "stat"), CancellationToken.None).ConfigureAwait(false));
                }
                catch (IOException exception)
                {
                    // A thread can exit between listing and reading; the others are still recorded.
                    _ = report.Append(task).Append(": ").Append(exception.Message).Append('\n');
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _ = report.Append("Reading the thread states failed: ").Append(exception.Message).Append('\n');
        }

        try
        {
            await services.FileSystem.GetFileWriter().WriteAllBytesAsync(Path.Combine(directory, "thread-states.txt"), Encoding.UTF8.GetBytes(report.ToString()), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The report is diagnostic only; the timeout failure and fixture cleanup proceed without it.
        }
    }

    private static void CloseBrowser(ISystemServices services, LinuxGpuContext graphics, IPlatformBrowser browser)
    {
        // CEF and the GLES context share this thread, so closure is pumped here rather than awaited.
        browser.RequestClose();
        long closing = services.Clock.GetTimestamp();
        while (!browser.IsClosed && services.Clock.GetElapsedTime(closing).TotalSeconds < 10)
        {
            graphics.Window.Pump();
            browser.Pump();
            Task.Delay(TimeSpan.FromMilliseconds(5), services.Clock).GetAwaiter().GetResult();
        }

        Assert.True(browser.IsClosed, "CEF must complete browser closure before shutdown.");
        browser.Shutdown();
    }

    private static void WaitForImportedColor(ISystemServices services, LinuxGpuContext graphics, IPlatformBrowser browser, LinuxSharedFrame importer, ImportStats stats, bool red, string evidence)
    {
        long start = services.Clock.GetTimestamp();
        int bestMatches = 0;
        SKBitmap? last = null;
        try
        {
            while (services.Clock.GetElapsedTime(start).TotalSeconds < 15)
            {
                graphics.Window.Pump();
                browser.PumpAndBeginFrame();
                if (stats.Failure is { } failure)
                {
                    throw new InvalidOperationException("Importing a CEF frame through LinuxSharedFrame failed.", failure);
                }

                if (stats.Imports > 0)
                {
                    last?.Dispose();
                    last = ReadImported(graphics, importer);
                    int matches = CountColor(last, red);
                    bestMatches = Math.Max(bestMatches, matches);
                    if (matches > 500)
                    {
                        SavePng(services, last, evidence);
                        return;
                    }
                }

                Task.Delay(TimeSpan.FromMilliseconds(5), services.Clock).GetAwaiter().GetResult();
            }

            if (last is not null)
            {
                SavePng(services, last, evidence);
            }

            Assert.Fail((red ? "The imported browser frame never showed the red button." : "After the click the imported browser frame never showed the green button.")
                + $" Frames imported: {stats.Imports} (last {stats.LastWidth}x{stats.LastHeight}, format {stats.LastFormat}, planes {stats.LastPlanes}); page ready: {browser.IsReady}; most matching pixels in one readback: {bestMatches}.");
        }
        finally
        {
            last?.Dispose();
        }
    }

    private static SKBitmap ReadImported(LinuxGpuContext graphics, LinuxSharedFrame importer)
    {
        SKSurface surface = importer.Surface;
        SKRectI bounds = surface.Canvas.DeviceClipBounds;
        graphics.Egl.FlushSkiaAndWait();
        var bitmap = new SKBitmap(new SKImageInfo(bounds.Width, bounds.Height, SKColorType.Rgba8888, SKAlphaType.Premul));
        if (!surface.ReadPixels(bitmap.Info, bitmap.GetPixels(), bitmap.RowBytes, 0, 0))
        {
            bitmap.Dispose();
            throw new InvalidOperationException("Reading back the imported browser frame failed.");
        }

        return bitmap;
    }

    private static int CountColor(SKBitmap bitmap, bool red)
    {
        int matches = 0;
        ReadOnlySpan<byte> pixels = bitmap.GetPixelSpan();
        for (int index = 0; index + 3 < pixels.Length; index += 4)
        {
            // RGBA8888: red is (255, 0, 0); lime is (0, 255, 0).
            byte first = pixels[index];
            byte second = pixels[index + 1];
            if (pixels[index + 2] < 35 && (red ? first > 220 && second < 35 : first < 35 && second > 220))
            {
                matches++;
            }
        }

        return matches;
    }

    private static void SavePng(ISystemServices services, SKBitmap bitmap, string path)
    {
        using SKData png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        services.FileSystem.GetFileWriter().WriteAllBytesAsync(path, png.ToArray(), CancellationToken.None).GetAwaiter().GetResult();
    }

    private static void DrawRecordingPattern(SKCanvas canvas, bool reverse)
    {
        canvas.Clear(SKColors.Black);
        using var paint = new SKPaint { IsAntialias = false };
        paint.Color = reverse ? SKColors.Yellow : SKColors.Red;
        canvas.DrawRect(0, 0, 128, 128, paint);
        paint.Color = reverse ? SKColors.Blue : SKColors.Lime;
        canvas.DrawRect(128, 0, 128, 128, paint);
        paint.Color = reverse ? SKColors.Lime : SKColors.Blue;
        canvas.DrawRect(0, 128, 128, 128, paint);
        paint.Color = reverse ? SKColors.Red : SKColors.Yellow;
        canvas.DrawRect(128, 128, 128, 128, paint);
    }

    private static SKBitmap DrawFrame(LinuxGpuContext graphics, OrbScene scene, double seconds)
    {
        using SKSurface surface = graphics.CreateWindowTarget();
        SKSizeI size = graphics.Window.Size;
        surface.Canvas.Clear(SKColors.Black);
        scene.Draw(surface.Canvas, seconds, CenteredOrbSlot.In(size), OrbPose.AtRest(OrbLook.Idle));
        surface.Flush();
        graphics.Egl.FlushSkiaAndWait();
        var bitmap = new SKBitmap(new SKImageInfo(size.Width, size.Height, SKColorType.Rgba8888, SKAlphaType.Premul));
        if (!surface.ReadPixels(bitmap.Info, bitmap.GetPixels(), bitmap.RowBytes, 0, 0))
        {
            bitmap.Dispose();
            throw new InvalidOperationException("Linux GPU validation readback failed.");
        }

        graphics.Present();
        return bitmap;
    }

    /// <summary>What the importing frame sink saw.</summary>
    private sealed class ImportStats
    {
        internal int Imports { get; set; }

        internal int LastWidth { get; set; }

        internal int LastHeight { get; set; }

        internal int LastFormat { get; set; }

        internal int LastPlanes { get; set; }

        internal ulong LastModifier { get; set; }

        internal Exception? Failure { get; set; }
    }

    /// <summary>
    /// Imports every main-layer CEF frame through the published LinuxSharedFrame path, as the Linux desktop does, behind the
    /// shared recording frame sink.
    /// </summary>
    private sealed class ImportingFrameSink
    {
        private readonly ISystemServices _services;
        private readonly LinuxSharedFrame _importer;
        private readonly ImportStats _stats;
        private bool _firstSeen;

        private ImportingFrameSink(ISystemServices services, LinuxSharedFrame importer, ImportStats stats)
        {
            _services = services;
            _importer = importer;
            _stats = stats;
        }

        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1031", Justification = "A native Chromium callback cannot propagate a managed exception; the fixture rethrows it from its pump loop.")]
        public void OnAcceleratedFrame(scoped in BrowserGpuBuffer buffer, int format, int width, int height, int visibleX, int visibleY, int visibleWidth, int visibleHeight, bool popup)
        {
            if (popup)
            {
                return;
            }

            // GPU run 46193280658 ended in SIGSEGV (exit 139) right after "browser started" with no frame counted; these
            // stages show whether the crash precedes CEF's first frame, is inside DENICE's import, or follows it.
            bool first = !_firstSeen;
            if (first)
            {
                _firstSeen = true;
                FixtureChildProcess.Stage(_services, string.Create(System.Globalization.CultureInfo.InvariantCulture, $"first frame callback {width}x{height}, format {format}, planes {buffer.Planes.Length}, modifier 0x{buffer.Modifier:X}"));
            }

            try
            {
                _importer.Copy(in buffer, format, width, height);
                if (first)
                {
                    FixtureChildProcess.Stage(_services, "first frame imported");
                }

                _stats.Imports++;
                _stats.LastWidth = width;
                _stats.LastHeight = height;
                _stats.LastFormat = format;
                _stats.LastPlanes = buffer.Planes.Length;
                _stats.LastModifier = buffer.Modifier;
            }
            catch (Exception error)
            {
                _stats.Failure ??= error;
            }
        }

        internal static IPlatformBrowserFrameSink Create(ISystemServices services, LinuxSharedFrame importer, ImportStats stats) => RecordingFrameSink.Create(new FrameLog(), new ImportingFrameSink(services, importer, stats).OnAcceleratedFrame);
    }
}
