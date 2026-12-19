// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.Failures;
using Denice.CrossPlatform.Linux.Browser;
using Denice.CrossPlatform.Linux.Desktop;
using Denice.CrossPlatform.Linux.Native.Hardware.Desktop;
using Denice.CrossPlatform.Linux.Native.Hardware.Recording;
using Denice.CrossPlatform.Linux.Recording;
using Denice.Desktop;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;
using Denice.Desktop.Frames;
using Denice.Desktop.Recording;
using Denice.Desktop.Settings;
using Denice.Engine;
using Denice.TestHelpers;
using SkiaSharp;
using Xilium.CefGlue;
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
    private const string SoftwareSecondBrowserScenario = "software-" + SecondBrowserScenario.Name;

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
    /// What the device-free output of a fixture that records the mix does with the slots a late wake missed: on Linux the
    /// mixer plays through a PulseAudio playback stream, which requests every frame of its timeline and plays a late request
    /// from its server buffer, so the output renders the missed slots rather than skipping them as a Core Audio device does.
    /// </summary>
    private const FakeMixerOutput.MissedSlots LinuxMissedSlots = FakeMixerOutput.MissedSlots.Render;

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

    /// <summary>
    /// How far, in samples, the lead ramp's start in the decoded recording may be from where it was handed to the encoder:
    /// 1 ms. FFmpeg's AAC encoder at 128 kbit/s moves a ramp's start, as <see cref="LossyRampAnalysis"/> finds it, by 0-1
    /// samples (measured offline at six positions); the encoder's start delay, unskipped, moves it by 1024.
    /// </summary>
    private const int PushedOnsetTolerance = 48;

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
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        using var graphics = LinuxGpuContext.Create(SceneDrawing.Width, SceneDrawing.Height);
        graphics.Window.Pump(ServiceLookup.Get<IPlatformBrowser>(), SceneFit.FollowsWindow);
        using (OrbScene scene = OrbScene.Create((width, height) => graphics.Egl.CreateSurface(width, height) ?? throw new InvalidOperationException("Skia could not allocate the orb's particle sprite.")))
        using (SKBitmap first = DrawFrame(graphics, scene, 0))
        using (SKBitmap second = DrawFrame(graphics, scene, 5))
        {
            Assert.False(first.Bytes.AsSpan().SequenceEqual(second.Bytes));
            _output.WriteLine("GL renderer: " + graphics.Renderer);
            _output.WriteLine("EGL extensions: " + graphics.Extensions);
            _output.WriteLine("EGL client version: " + LinuxGpuContext.EglClientVersion);
            _output.WriteLine("EGL client extensions: " + LinuxGpuContext.EglClientExtensions);
            _output.WriteLine("Distinct GPU framebuffers and successful EGL presentation calls; displayed scanout, CEF import, audio and encoding were not tested.");
        }

        graphics.Dispose();
        Assert.False(graphics.CleanupFailed);
    }

    [Fact]
    [Trait("Category", "GpuHardware")]
    public void RecordingDestinationCreatesExclusivelyAndPreservesExistingBytes()
    {
        using TestLayer t = TestLookup.BeginReal();
        RecordingFileMaker createFile = ServiceLookup.Get<RecordingFileMaker>();
        string directory = ServiceLookup.Get<IDirectoryWriter>().CreateTempSubdirectory("denice-linux-recording-");
        try
        {
            string existing = Path.Combine(directory, "existing.mp4");
            ServiceLookup.Get<IFileWriter>().WriteAllText(existing, "existing recording");
            Assert.Throws<IOException>(() => createFile(existing));
            Assert.Equal("existing recording", ServiceLookup.Get<IFileReader>().ReadAllText(existing));
            string created = Path.Combine(directory, "new.mp4");
            using (var handle = createFile(created))
            {
                Assert.False(handle.IsInvalid);
                Assert.Throws<IOException>(() => createFile(created));
            }

            Assert.Empty(ServiceLookup.Get<IFileReader>().ReadAllBytes(created));
            string missingParent = Path.Combine(directory, "missing", "output.mp4");
            Assert.Throws<IOException>(() => createFile(missingParent));
            Assert.False(ServiceLookup.Get<IFileReader>().Exists(missingParent));
        }
        finally
        {
            ServiceLookup.Get<IDirectoryWriter>().DeleteDirectory(directory, true);
        }
    }

    [Fact]
    [Trait("Category", "GpuHardware")]
    public void HardwareEncoderFinalizesGpuFramesWithOriginalTimestamps()
    {
        // The encoder records the registered window's presented frame: the platform is registered fresh on this test's
        // layer, so the window and encoder it opens are this test's. A hardware fixture measures real time on the real clock.
        using TestLayer t = TestLookup.BeginReal();
        t.Register(PlatformServices.Register);
        TimeProvider clock = ServiceLookup.Get<TimeProvider>();
        string path = HardwareArtifact(_output, "linux-hardware.mp4");
        using var window = (LinuxDesktopWindow)ServiceLookup.Get<IDesktopWindow>();
        window.Open(256, 256, new CallbackFailures());
        IVideoEncoder encoder = ServiceLookup.Get<IVideoEncoder>();

        // The recording runs through the shared pipeline on this test's thread, at 50 frames per second so each frame
        // lasts 0.02 seconds, and no frame is submitted before its slot, as the desktop's frame clock paces it. Each
        // captured frame also waits for the pipeline's readiness, which keeps the silent audio track moving: mp4mux takes
        // video only as far as the audio reaches. Across the 0.4-second gap before frame 30, frame 29 stays on screen: no
        // copy of it is encoded.
        RecordingPipeline pipeline = RecordingPipeline.Create();
        _ = pipeline.Start(() => StartedAt256(encoder, path), _ => { }, framesPerSecond: 50);

        // This thread is the frames thread: the window's context is current on it from here. One presented frame at the
        // recording size makes the window's presentation texture, and the pattern is drawn straight into it; each capture
        // draws it into the recording texture, which CUDA copies on its stream without a GL finish.
        window.BeginDrawing();
        FakeEglGraphics.Present(window, 0, new SKSizeI(256, 256));
        LinuxOwnedTexture texture = window.Presented;
        long started = clock.GetTimestamp();
        for (int frame = 0; frame < 60; frame++)
        {
            DrawRecordingPattern(texture.Surface.Canvas, frame >= 30);
            long frameIndex = 100 + frame + (frame >= 30 ? 20 : 0);
            TimeSpan slot = TimeSpan.FromSeconds((frameIndex - 100) / 50d);
            while (!pipeline.IsReadyForFrame() || clock.GetElapsedTime(started) < slot)
            {
                Assert.True(clock.GetElapsedTime(started) < TimeSpan.FromSeconds(30), "GPU encoder did not become ready within 30 seconds.");
                window.PumpEvents(SceneFit.FollowsWindow);
                Thread.Yield();
            }

            pipeline.RecordFrame(frameIndex);
        }

        pipeline.StopIntake();
        pipeline.Finish();
        window.EndDrawing();
        _output.WriteLine("Hardware H.264 encoder: " + pipeline.EncoderName);
        _output.WriteLine($"Captured {pipeline.AcceptedFrames} of 60 GPU frames, dropped {pipeline.DroppedFrames}: PTS 2.00 through 2.58 seconds, then 3.00 through 3.58 seconds, frame 29 on screen through the gap. Quadrants switch at frame 30. The AAC track is silence from 0 to 3.60 seconds. MP4 decode must verify the retained artifact separately.");
        RecordingAssert.NoError(pipeline.RecordingError);
        Assert.Equal(60, pipeline.AcceptedFrames);
        Assert.False(string.IsNullOrEmpty(pipeline.EncoderName));
        Assert.NotEmpty(ServiceLookup.Get<IFileReader>().ReadAllBytes(path));
    }

    [Fact]
    [Trait("Category", "GpuHardware")]
    public void HardwareEncoderKeepsUnevenFrameTimes()
    {
        // GStreamer's NVENC encoder and mp4mux, fed only captured frames at uneven slots (UnevenFrameTimesProof).
        using TestLayer t = TestLookup.BeginReal();
        t.Register(PlatformServices.Register);
        string path = HardwareArtifact(_output, "linux-uneven-frame-times.mp4");
        using var window = (LinuxDesktopWindow)ServiceLookup.Get<IDesktopWindow>();
        window.Open(256, 256, new CallbackFailures());
        window.BeginDrawing();

        // The encoder starts first, as the desktop starts it: its start gives the window the recording size, so the frame
        // presented next makes the recorded texture the pattern is drawn into.
        IVideoEncoder encoder = StartedAt256(ServiceLookup.Get<IVideoEncoder>(), path);
        FakeEglGraphics.Present(window, 0, new SKSizeI(256, 256));
        LinuxOwnedTexture texture = window.RecordedTexture();

        UnevenFrameTimesProof.Record(encoder, frame => DrawRecordingPattern(texture.Surface.Canvas, frame % 2 == 1), () => window.PumpEvents(SceneFit.FollowsWindow), ServiceLookup.Get<TimeProvider>());
        window.EndDrawing();

        UnevenFrameTimesProof.AssertTimes(path, _output);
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
        using TestLayer t = TestLookup.BeginReal();
        string directory = Path.Combine(ServiceLookup.Get<IEnvironment>().GetBaseDirectory(), "software-fixture-output", SoftwareBrowserAudioScenario);
        await FixtureChildProcess.RunToSuccessAsync(_output, SoftwareBrowserAudioScenario, directory, [], (processId, artifacts) => CaptureThreadStatesAsync(processId, artifacts));
    }

    [Fact]
    [Trait("Category", "GpuHardware")]
    [Trait(TestStability.Trait, TestStability.Unstable)]
    [Trait(TestStability.CauseTrait, CefXFreeAllocatorMismatch)]
    [Trait(TestStability.SignatureTrait, CefXFreeAbort)]
    public async Task CefDmaBufFramesImportThroughLinuxSharedFrameAndKeepTheirColors()
    {
        // CEF must run on the main application thread, so the scenario runs in a bounded child of this executable.
        using TestLayer t = TestLookup.BeginReal();
        string directory = Path.Combine(ServiceLookup.Get<IEnvironment>().GetBaseDirectory(), "hardware-fixture-output");
        await FixtureChildProcess.RunToSuccessAsync(_output, CefImportScenario, directory, [], (processId, artifacts) => CaptureThreadStatesAsync(processId, artifacts));
    }

    [Fact]
    [Trait("Category", "GpuHardware")]
    public void APlatformRegisteredFreshAfterGStreamerStartedInTheProcessCreatesPackagedElements()
    {
        // GStreamer and the media import resolver are the process's: production's media owner initializes them, and the
        // media owner of a platform registered fresh on a test layer finds them initialized and adopts the packaged prefix.
        using TestLayer production = TestLookup.Begin(Unfaked.Production);
        string directory = ServiceLookup.Get<IEnvironment>().GetBaseDirectory();
        ServiceLookup.Get<IGstMedia>().Initialize(directory);
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        t.Register(PlatformServices.Register);
        IGstMedia fresh = ServiceLookup.Get<IGstMedia>();

        fresh.Initialize(directory);
        nint element = fresh.CreateElement("appsrc", "libgstapp.so", "fresh-platform-source");

        Assert.NotEqual(0, element);
        fresh.Release(element);
    }

    [Fact]
    [Trait("Category", "GpuHardware")]
    public void ADesktopRecordingThatCannotStart_EndsBeforeTheBrowserStarts_AndKeepsTheExistingFile()
    {
        // No CEF frame is involved: the recorder (GStreamer, CUDA and the hardware encoder) is created before the mixer and
        // the browser start, and the existing destination refuses it. CEF is never loaded, so this runs in-process.
        // The platform is registered fresh on this test's layer, so the desktop it runs is this test's.
        using TestLayer t = TestLookup.BeginReal();
        t.Register(PlatformServices.Register);
        string output = Path.Combine(ServiceLookup.Get<IEnvironment>().GetBaseDirectory(), "hardware-fixture-output");
        ServiceLookup.Get<IDirectoryWriter>().CreateDirectory(output);
        string existing = Path.Combine(output, "desktop-recording-existing.mp4");
        ServiceLookup.Get<IFileWriter>().WriteAllText(existing, "existing recording");
        using var refusedOutput = new FakeMixerOutput();
        t.Use<IMixerOutput>(refusedOutput);
        IPlatformDesktop refused = ServiceLookup.Get<IPlatformDesktop>();

        _ = t.Settings(s => s.Run(existing, 1));
        Assert.Throws<IOException>(() => refused.RunAndShutDown(run => run.Run(FixedApplicationSession.Create(new Uri("http://127.0.0.1/")), QuietStartup.Create(ServiceLookup.Get<TimeProvider>()))));

        Assert.Equal("existing recording", ServiceLookup.Get<IFileReader>().ReadAllText(existing));
        Assert.Equal(0, refusedOutput.Cycles);
        Assert.Contains("Rendered 0 frames;", refused.LastFrameStatistics, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Category", "GpuHardware")]
    [Trait("Diagnostic", AudioWarmupDiagnostic)]
    [Trait(AudioOutputTrait, AudioOutputDiagnostic)]
    [Trait(TestStability.Trait, TestStability.Unstable)]
    [Trait(TestStability.CauseTrait, CefXFreeAllocatorMismatch)]
    [Trait(TestStability.SignatureTrait, CefXFreeAbort)]
    public async Task DesktopRecordingCarriesVideoAndBrowserAudioFromTheFirstSample()
    {
        using TestLayer t = TestLookup.BeginReal();
        if (AudioDiagnosticSelected("Diagnostic", AudioWarmupDiagnostic))
        {
            await RunAudioDiagnosticAsync(AudioWarmupPreparedScenario);
            return;
        }

        if (AudioDiagnosticSelected(AudioOutputTrait, AudioOutputDiagnostic))
        {
            await RunAudioDiagnosticAsync(AudioOutputProductionScenario);
            return;
        }

        // The desktop's CEF runs on the main application thread, so the scenario runs in a bounded child of this executable.
        string directory = Path.Combine(ServiceLookup.Get<IEnvironment>().GetBaseDirectory(), "hardware-fixture-output");
        await FixtureChildProcess.RunToSuccessAsync(_output, DesktopRecordingScenario, directory, [], (processId, artifacts) => CaptureThreadStatesAsync(processId, artifacts));
    }

    /// <summary>
    /// A second browser instance with its own request context beside DENICE's own (<see cref="SecondBrowserScenario"/>),
    /// on the Linux GPU.
    /// </summary>
    /// <returns>The fixture run.</returns>
    [Fact]
    [Trait("Category", "GpuHardware")]
    public Task SecondBrowserInstanceRunsInItsOwnRequestContext() => RunBrowserScenarioAsync(_output, SecondBrowserScenario.Name);

    /// <summary>The same with SwiftShader, for the hosted Linux legs, which have no GPU.</summary>
    /// <returns>The fixture run.</returns>
    [Fact]
    [Trait("Category", "SoftwareGraphics")]
    public Task SecondBrowserInstanceRunsInItsOwnRequestContextWithSoftwareGraphics() => RunBrowserScenarioAsync(_output, SoftwareSecondBrowserScenario);

    private static async Task RunBrowserScenarioAsync(ITestOutputHelper output, string scenario)
    {
        using TestLayer t = TestLookup.BeginReal();
        string directory = Path.Combine(ServiceLookup.Get<IEnvironment>().GetBaseDirectory(), "fixture-output", scenario);
        await FixtureChildProcess.RunToSuccessAsync(output, scenario, directory, [], (processId, artifacts) => CaptureThreadStatesAsync(processId, artifacts)).ConfigureAwait(false);
    }

    private static void AssertSecondBrowser(TestLayer t, bool software)
    {
        if (software)
        {
            t.Wrap<IChromiumHost>(host => new SoftwareGraphicsChromiumHost(host, SoftwareGraphicsChromiumHost.SwiftShader));
        }

        using var speakers = new FakeMixerOutput();
        SecondBrowserScenario.RunOnSilentMixer(t, speakers, browser => browser.PumpAndBeginFrame, ServiceLookup.Get<TimeProvider>(), FixtureChildProcess.Stage);
    }

    /// <summary>Runs only the selected CEF fixture, on the OS main thread.</summary>
    /// <remarks>A managed exception it ends with is reported and exits it with <see cref="FixtureChildProcess.FailedExitCode"/>.</remarks>
    private static int Main(string[] args) => FixtureChildProcess.RunMain(() => RunFixture(args));

    /// <summary>The fixture child's Main body.</summary>
    private static int RunFixture(string[] args)
    {
        // The child runs one scenario, so its layer is the whole process's: native threads (PulseAudio and ALSA callbacks,
        // Chromium's audio threads, GStreamer) see what the scenario puts on it. Its home is its scenario's folder in the
        // fixture's output folder, so the browser's cache and chromium.log stay with the fixture's evidence; the test
        // listing has none.
        using TestLayer t = TestLookup.BeginForProcess(Unfaked.Production, FixtureChildProcess.Home(args));
        if (args is [TestStability.UnstableTestsListing])
        {
            WriteUnstableTests();
            return 0;
        }

        FixtureChildProcess.Begin(t);
        Action<TestLayer, string>? scenario = args.Length != 2 ? null : args[0] switch
        {
            CefImportScenario => AssertCefImport,
            DesktopRecordingScenario => AssertDesktopRecording,
            AudioWarmupColdScenario => (layer, output) => RecordAudioWarmup(layer, output, warm: false),
            AudioWarmupPreparedScenario => (layer, output) => RecordAudioWarmup(layer, output, warm: true),
            AudioOutputProductionScenario => (layer, output) => RecordAudioWarmup(layer, output, warm: false, productionOutput: true),
            SpeechRecoveryScenario => AssertSpeechRecovery,
            SoftwareBrowserAudioScenario => AssertSoftwareBrowserAudio,
            SecondBrowserScenario.Name => (layer, _) => AssertSecondBrowser(layer, software: false),
            SoftwareSecondBrowserScenario => (layer, _) => AssertSecondBrowser(layer, software: true),
            ScreenSlice.Scenario => AssertScreen,
            DiagnosticsSlice.Scenario => AssertDiagnostics,
            _ => null,
        };
        if (scenario is null)
        {
            return 2;
        }

        FixtureChildProcess.Stage("start " + args[0]);
        scenario(t, args[1]);

        ServiceLookup.Get<IConsole>().WriteLine("Native fixture completed: " + args[0]);
        return 0;
    }

    /// <summary>Writes each <see cref="TestStability.Unstable"/> test of this class with its cause and signature, read from the tests' own traits.</summary>
    private static void WriteUnstableTests()
    {
        foreach (System.Reflection.MethodInfo method in typeof(DesktopGpuTests).GetMethods())
        {
            Dictionary<string, string> traits = method.GetCustomAttributesData()
                .Where(attribute => attribute.AttributeType == typeof(TraitAttribute))
                .ToDictionary(attribute => (string)attribute.ConstructorArguments[0].Value!, attribute => (string)attribute.ConstructorArguments[1].Value!, StringComparer.Ordinal);
            if (traits.TryGetValue(TestStability.Trait, out string? stability) && string.Equals(stability, TestStability.Unstable, StringComparison.Ordinal))
            {
                ServiceLookup.Get<IConsole>().WriteLine(method.DeclaringType!.FullName + "." + method.Name + "\t" + traits[TestStability.CauseTrait] + "\t" + traits[TestStability.SignatureTrait]);
            }
        }
    }

    private static void AssertCefImport(TestLayer t, string output)
    {
        // Real CEF offscreen with shared textures: every accelerated frame goes through the published LinuxSharedFrame
        // import (DMA-BUF to EGLImage, copied into a picture on the import context, which waits for that copy's fence only),
        // and the picture's pixels are read back on the import context and checked.
        const string html = "<html><body style='margin:0;background:#000'><button onclick=\"this.style.background='lime'\" style='border:0;background:red;width:150px;height:80px'>Click</button></body></html>";

        // No page audio is involved: the browser mixer plays a device-free output and no redirection is installed.
        using var graphics = LinuxGpuContext.Create(SceneDrawing.Width, SceneDrawing.Height);
        var importer = LinuxSharedFrame.Create(graphics);
        ServiceLookup.Get<IConsole>().WriteLine(importer.IsSurfaceless ? "Import context: surfaceless." : "Import context: on a 1x1 pbuffer.");
        var stats = new ImportStats();
        using var speakers = new FakeMixerOutput();
        t.Use<IBrowserAudioRedirection>(new FakeAudioRedirection([]));
        using BrowserMixer mixer = StartBrowserMixer(t, speakers, ImportingFrameSink.Create(importer, stats), DelegatingAudioSink.Silent());
        FixtureChildProcess.Stage("browser create");
        IPlatformBrowser browser = ServiceLookup.Get<IPlatformBrowser>();
        try
        {
            browser.Start(new Uri("data:text/html," + Uri.EscapeDataString(html)), SceneDrawing.Width, SceneDrawing.Height);
            FixtureChildProcess.Stage("browser started");
            WaitForImportedColor(graphics, browser, stats, red: true, Path.Combine(output, "cef-import-red.png"));
            FixtureChildProcess.Stage("red button imported");
            Assert.True(browser.IsReady);
            browser.MouseMove(40, 40, false);
            browser.MouseClick(40, 40, 0, false, 1);
            browser.MouseClick(40, 40, 0, true, 1);
            WaitForImportedColor(graphics, browser, stats, red: false, Path.Combine(output, "cef-import-green.png"));
            ServiceLookup.Get<IConsole>().WriteLine($"CEF DMA-BUF frames imported through LinuxSharedFrame: {stats.Imports}; last coded size {stats.LastWidth}x{stats.LastHeight}, CEF format {stats.LastFormat}, planes {stats.LastPlanes}, modifier 0x{stats.LastModifier:x}.");
            ServiceLookup.Get<IConsole>().WriteLine("Imported pixels read back: the page's red button, then green after a click. Displayed scanout, audio and encoding of browser frames were not tested.");
        }
        finally
        {
            CloseBrowser(graphics, browser);
            if (stats.Picture is { } picture)
            {
                LinuxSharedFrame.DeletePicture(picture);
            }

            importer.Dispose();
            graphics.BindForRelease();
        }

        Assert.False(importer.CleanupFailed);
        Assert.Null(stats.Failure);
    }

    /// <summary>
    /// Real CEF on SwiftShader with the Linux browser-audio redirection: a click on the page plays a tone, which Chromium
    /// opens as a PulseAudio stream; it must reach the browser mixer, whose output pulls it like a device without reaching
    /// one, and the browser's audio sink. CEF shutdown must leave no redirected stream open, which the browser reports as a
    /// mixer failure. No accelerated frame arrives on a host without a GBM device, so the click waits for the loaded page.
    /// </summary>
    private static void AssertSoftwareBrowserAudio(TestLayer t, string output)
    {
        // The fixture child measures real time on the real clock.
        TimeProvider clock = ServiceLookup.Get<TimeProvider>();
        using var speakers = new FakeMixerOutput();
        var log = new MixerHarness.SinkLog();
        var frames = new FrameLog();
        t.Wrap<IChromiumHost>(host => new SoftwareGraphicsChromiumHost(host, SoftwareGraphicsChromiumHost.SwiftShader));
        using BrowserMixer mixer = StartBrowserMixer(t, speakers, RecordingFrameSink.Create(frames), MixerHarness.LoggingSink.Create(log));
        IPlatformBrowser browser = ServiceLookup.Get<IPlatformBrowser>();
        Action pump = browser.PumpAndBeginFrame;
        try
        {
            browser.Start(new Uri("data:text/html," + Uri.EscapeDataString(TonePage)), 400, 200);
            FixtureChildProcess.Stage("browser started with the audio redirection installed");
            BrowserAudioScenario.ClickUntilTone(browser, pump, clock, () => browser.IsReady, log, stage => FixtureChildProcess.Stage(stage));
        }
        finally
        {
            BrowserAudioScenario.Close(browser, pump, clock);
        }

        IReadOnlyList<MixerHarness.SinkLog.Tone> tones = log.Tones();
        FixtureChildProcess.Stage($"tones heard by the mixer: {string.Join(", ", tones.Select(tone => tone.Hertz.ToString("F0", CultureInfo.InvariantCulture) + " Hz"))}; mixer output cycles {speakers.Cycles}; accelerated frames {frames.Frames}");
        Assert.NotEmpty(tones);
        Assert.InRange(tones[0].Hertz, 400, 480);
        BrowserAudioScenario.AssertEndedCleanly(log, ServiceLookup.Get<MixerCore>());
    }

    /// <summary>
    /// The Linux desktop's --record path end to end on the GPU: the compositor's frames go through the hardware encoder and
    /// the browser mixer's drained audio, what the device output plays, goes to the same MP4's audio track. The mixer plays
    /// through a device-free test output, so the runner needs no sound device. The page plays a lead ramp, 2 s of silence,
    /// an after-silence ramp and a tail ramp; the decoded AAC track must carry all three, complete, at the page's spacing,
    /// with silence between (<see cref="LossyRampAnalysis"/>).
    /// </summary>
    private static void AssertDesktopRecording(TestLayer t, string output)
    {
        string recording = Path.Combine(output, "linux-desktop-recording.mp4");
        using var speakers = new FakeMixerOutput(missedSlots: LinuxMissedSlots);
        WindowSizeHost? host = null;
        var pushed = new PushedAudio();
        t.Use<IMixerOutput>(speakers).Wrap<IVideoEncoder>(encoder => host = new WindowSizeHost(encoder)).Wrap<AudioInputMaker>(maker => recording => pushed.Over(maker(recording)));
        IPlatformDesktop desktop = ServiceLookup.Get<IPlatformDesktop>();

        // The ramps start once the boot show has finished and its sound has played out, and the track is measured from
        // there: the show's sound plays before it, and the ramps after it.
        long zero = ServiceLookup.Get<TimeProvider>().GetTimestamp();
        var startupLines = new ConcurrentQueue<string>();
        var showFinished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        IStartupTimeline startup = new StartupTimeline(zero, startupLines.Enqueue, () => showFinished.TrySetResult());
        Task<double> bootShowOver = Task.Run(async () =>
        {
            await WaitForBootShowAsync(() => BootShowOver(showFinished.Task)).ConfigureAwait(false);
            return ServiceLookup.Get<TimeProvider>().GetElapsedTime(zero).TotalMilliseconds;
        });
        Task<string> ramps = Task.Run(async () =>
        {
            _ = await bootShowOver.ConfigureAwait(false);
            return await StartRampsAsync(ServiceLookup.Get<TimeProvider>()).ConfigureAwait(false);
        });
        FixtureChildProcess.Stage("recording run");
        _ = t.Settings(s => s.Override(BrowserSettings.DebugPort, RecordingDebugPort).Run(recording, RecordingSeconds));
        int exit = desktop.RunAndShutDown(run => run.Run(FixedApplicationSession.Create(new Uri("data:text/html," + Uri.EscapeDataString(RampPage))), startup));
        ServiceLookup.Get<IConsole>().WriteLine(desktop.LastFrameStatistics);
        ServiceLookup.Get<IConsole>().WriteLine("Recording artifact: " + recording);
        Assert.Equal(0, exit);
        RecordingAssert.NoError(desktop.LastRecordingError);
        Assert.Null(desktop.LastAudioError);
        Assert.True(ramps.IsCompleted, "The page's ramps were not started during the recording.");
        Assert.Equal("\"running\"", ramps.GetAwaiter().GetResult());

        IReadOnlyList<Mp4Track> tracks = Mp4Track.Read(ServiceLookup.Get<IFileReader>().ReadAllBytes(recording));
        ServiceLookup.Get<IConsole>().WriteLine("MP4 tracks: " + string.Join("; ", tracks));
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
        SKSizeI window = EncoderSize.Even(host?.RecordedWindowSize ?? throw new InvalidOperationException("The run created no recording encoder."));
        Assert.True(video.Width == window.Width && video.Height == window.Height, "The recording is not at the window's pixel size " + window + ": " + video);
        Assert.True(Math.Abs(audio.DurationSeconds - video.DurationSeconds) <= 0.1, "The audio track does not cover the video: " + audio + " / " + video);

        AssertRampsAfterTheBootShow(recording, audio, pushed, StartupEventMilliseconds(startupLines, "first-frame"), bootShowOver.GetAwaiter().GetResult());
        ServiceLookup.Get<IConsole>().WriteLine(string.Create(CultureInfo.InvariantCulture, $"Speaker cycles with sound: {speakers.AudibleCycles} of {speakers.Cycles}. The decoded AAC track carries the lead, after-silence and tail ramps complete, within RMS {LossyRampAnalysis.RmsBound} and ±{LossyRampAnalysis.OnsetTolerance} samples of the page's spacing, with silence between."));
    }

    /// <summary>
    /// The recorded audio itself, decoded: after the boot show and its sound, the ramps must be complete, in place and
    /// separated by silence. The recording starts at the first frame; the track is measured from the boot show's end there,
    /// two AAC frames later so the encoder's priming cannot carry the show's last samples past the cut. The lead ramp must
    /// also start in the decoded track where it was handed to the encoder (<see cref="AssertTheEncoderDelayIsSkipped"/>).
    /// </summary>
    private static void AssertRampsAfterTheBootShow(string recording, Mp4Track audio, PushedAudio pushed, double firstFrameMs, double bootShowOverMs)
    {
        float[] left = new LinuxRecordingDecoder(ServiceLookup.Get<IFileReader>(), ServiceLookup.Get<TimeProvider>()).DecodeLeftChannel(recording);
        foreach (LossyRampAnalysis.Segment segment in LossyRampAnalysis.Find(left))
        {
            ServiceLookup.Get<IConsole>().WriteLine("Recorded ramp: " + segment);
        }

        int from = (int)Math.Round((bootShowOverMs - firstFrameMs) * 48) + (2 * LossyRampAnalysis.AacFrame);
        ServiceLookup.Get<IConsole>().WriteLine(string.Create(CultureInfo.InvariantCulture, $"The ramps are measured from {from / 48000.0:F3} s, after the boot show and its sound."));
        Assert.InRange(from, 0, left.Length);
        List<string> failures = LossyRampAnalysis.CheckLeadGapAfterTail(left[from..], LeadToAfterSeconds, AfterToTailSeconds);
        Assert.True(failures.Count == 0, string.Join("\n", failures));
        AssertTheEncoderDelayIsSkipped(audio, left, pushed.Left(), from);
    }

    /// <summary>
    /// The recording's sound is not late against its picture by the AAC encoder's start delay: the audio track's edit list
    /// starts exactly the delay (1024 frames, 21.3 ms) into its media, and the lead ramp starts in the decoded track within
    /// <see cref="PushedOnsetTolerance"/> samples of the sample position it was handed to the encoder at, which is its
    /// place against the video's frame times. Without the skip it decodes 1024 samples late.
    /// </summary>
    private static void AssertTheEncoderDelayIsSkipped(Mp4Track audio, float[] decoded, float[] handedOver, int from)
    {
        Assert.Equal(GstAudioBranch.EncoderDelayFrames / (double)IAudioTrackInput.SampleRate, audio.FirstMediaSeconds, 9);
        Assert.InRange(from, 0, handedOver.Length);
        LossyRampAnalysis.Segment recorded = LossyRampAnalysis.Find(decoded[from..])[0];
        List<LossyRampAnalysis.Segment> encoded = LossyRampAnalysis.Find(handedOver[from..]);
        Assert.True(encoded.Count > 0, "No ramp was handed to the encoder after the boot show.");
        int lateBy = recorded.Onset - encoded[0].Onset;
        ServiceLookup.Get<IConsole>().WriteLine(string.Create(CultureInfo.InvariantCulture, $"The lead ramp starts {lateBy} samples ({lateBy / 48.0:F2} ms) after where it was handed to the encoder; the audio edit starts {audio.FirstMediaSeconds * 1000:F2} ms into its media."));
        Assert.InRange(lateBy, -PushedOnsetTolerance, PushedOnsetTolerance);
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

    private static bool BootShowOver(Task showFinished) => showFinished.IsCompletedSuccessfully && ServiceLookup.Get<MixerCore>().HostSoundsPlayed;

    /// <summary>Waits until the boot show is over (<see cref="BootShowOver"/>), checking every 10 ms for at most 30 s.</summary>
    private static async Task WaitForBootShowAsync(Func<bool> bootShowOver)
    {
        TimeProvider clock = ServiceLookup.Get<TimeProvider>();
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
    private static async Task CaptureThreadStatesAsync(int processId, string directory)
    {
        var report = new StringBuilder();
        try
        {
            string tasks = Path.Combine(ProcessInformationRoot, processId.ToString(CultureInfo.InvariantCulture), "task");
            foreach (string task in ServiceLookup.Get<IDirectoryEnumerator>().EnumerateChildren(tasks).Select(child => child.FullPath).Order(StringComparer.Ordinal))
            {
                try
                {
                    _ = report.Append(await ServiceLookup.Get<IFileReader>().ReadAllTextAsync(Path.Combine(task, "stat"), CancellationToken.None).ConfigureAwait(false));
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
            await ServiceLookup.Get<IFileWriter>().WriteAllBytesAsync(Path.Combine(directory, "thread-states.txt"), Encoding.UTF8.GetBytes(report.ToString()), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The report is diagnostic only; the timeout failure and fixture cleanup proceed without it.
        }
    }

    /// <summary>Starts the registered encoder recording 256 x 256 to the path.</summary>
    /// <summary>
    /// The path a hardware fixture's recording is kept at, in hardware-fixture-output, written to the test output. The
    /// encoder writes it from native code, so the caller's layer is real (<see cref="TestLookup.BeginReal"/>) and the folder
    /// is made on the real disk.
    /// </summary>
    private static string HardwareArtifact(ITestOutputHelper output, string name)
    {
        string directory = Path.Combine(ServiceLookup.Get<IEnvironment>().GetBaseDirectory(), "hardware-fixture-output");
        ServiceLookup.Get<IDirectoryWriter>().CreateDirectory(directory);
        string path = Path.Combine(directory, name);
        output.WriteLine("Retained hardware encoder artifact: " + path);
        return path;
    }

    private static IVideoEncoder StartedAt256(IVideoEncoder encoder, string path)
    {
        encoder.Start(path, new SKSizeI(256, 256), FrameClock.DefaultFramesPerSecond);
        return encoder;
    }

    /// <summary>Puts the fixture's mixer output and browser sinks on the layer and starts the browser mixer the browser needs.</summary>
    private static BrowserMixer StartBrowserMixer(TestLayer t, IMixerOutput speakers, IPlatformBrowserFrameSink frames, IPlatformBrowserAudioSink audio)
    {
        t.Use(speakers).Use(frames).Use(audio);
        BrowserMixer mixer = ServiceLookup.Get<BrowserMixer>();
        mixer.Start(ServiceLookup.Get<TimeProvider>());
        return mixer;
    }

    private static void CloseBrowser(LinuxGpuContext graphics, IPlatformBrowser browser)
    {
        // CEF and the GLES context share this thread, so closure is pumped here rather than awaited.
        browser.RequestClose();
        long closing = ServiceLookup.Get<TimeProvider>().GetTimestamp();
        while (!browser.IsClosed && ServiceLookup.Get<TimeProvider>().GetElapsedTime(closing).TotalSeconds < 10)
        {
            graphics.Window.Pump(browser, SceneFit.FollowsWindow);
            browser.Pump();
            Task.Delay(TimeSpan.FromMilliseconds(5), ServiceLookup.Get<TimeProvider>()).GetAwaiter().GetResult();
        }

        Assert.True(browser.IsClosed, "CEF must complete browser closure before shutdown.");
        browser.Shutdown();
    }

    private static void WaitForImportedColor(LinuxGpuContext graphics, IPlatformBrowser browser, ImportStats stats, bool red, string evidence)
    {
        long start = ServiceLookup.Get<TimeProvider>().GetTimestamp();
        int bestMatches = 0;
        SKBitmap? last = null;
        try
        {
            while (ServiceLookup.Get<TimeProvider>().GetElapsedTime(start).TotalSeconds < 15)
            {
                graphics.Window.Pump(browser, SceneFit.FollowsWindow);
                browser.PumpAndBeginFrame();
                if (stats.Failure is { } failure)
                {
                    throw new InvalidOperationException("Importing a CEF frame through LinuxSharedFrame failed.", failure);
                }

                if (stats.Imports > 0)
                {
                    last?.Dispose();
                    last = ReadImported(stats.Picture!);
                    int matches = CountColor(last, red);
                    bestMatches = Math.Max(bestMatches, matches);
                    if (matches > 500)
                    {
                        SavePng(last, evidence);
                        return;
                    }
                }

                Task.Delay(TimeSpan.FromMilliseconds(5), ServiceLookup.Get<TimeProvider>()).GetAwaiter().GetResult();
            }

            if (last is not null)
            {
                SavePng(last, evidence);
            }

            Assert.Fail((red ? "The imported browser frame never showed the red button." : "After the click the imported browser frame never showed the green button.")
                + $" Frames imported: {stats.Imports} (last {stats.LastWidth}x{stats.LastHeight}, format {stats.LastFormat}, planes {stats.LastPlanes}); page ready: {browser.IsReady}; most matching pixels in one readback: {bestMatches}.");
        }
        finally
        {
            last?.Dispose();
        }
    }

    // On the import context, current on this thread: the copy's fence passed before the import returned.
    private static SKBitmap ReadImported(GpuTexture picture)
    {
        SKSurface surface = picture.Surface!;
        SKRectI bounds = surface.Canvas.DeviceClipBounds;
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

    private static void SavePng(SKBitmap bitmap, string path)
    {
        using SKData png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        ServiceLookup.Get<IFileWriter>().WriteAllBytesAsync(path, png.ToArray(), CancellationToken.None).GetAwaiter().GetResult();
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

    /// <summary>
    /// The recording's audio as it is handed to the encoder: each audio track input made for the recording
    /// (<see cref="AudioInputMaker"/>) writes the left channel of every block at its sample position here, then passes the
    /// block on unchanged.
    /// </summary>
    private sealed class PushedAudio
    {
        private readonly List<float> _left = [];

        /// <summary>Wraps one audio track input.</summary>
        /// <param name="input">The recording's own input.</param>
        /// <returns>The input that keeps what it is given.</returns>
        internal IAudioTrackInput Over(IAudioTrackInput input) => new Tap(this, input);

        /// <summary>Gets the left channel handed over so far, by sample position.</summary>
        /// <returns>A copy.</returns>
        internal float[] Left()
        {
            lock (_left)
            {
                return [.. _left];
            }
        }

        private void Keep(float[] interleaved, int frames, long samplePosition)
        {
            lock (_left)
            {
                int start = checked((int)samplePosition);
                while (_left.Count < start + frames)
                {
                    _left.Add(0);
                }

                for (int frame = 0; frame < frames; frame++)
                {
                    _left[start + frame] = interleaved[frame * IAudioTrackInput.Channels];
                }
            }
        }

        private sealed class Tap(PushedAudio pushed, IAudioTrackInput input) : IAudioTrackInput
        {
            public bool IsReady => input.IsReady;

            public void Write(float[] interleaved, int frames, long samplePosition)
            {
                pushed.Keep(interleaved, frames, samplePosition);
                input.Write(interleaved, frames, samplePosition);
            }

            public void Complete() => input.Complete();
        }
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

        internal GpuTexture? Picture { get; set; }

        internal Exception? Failure { get; set; }
    }

    /// <summary>
    /// Imports every main-layer CEF frame through the published LinuxSharedFrame path, as the Linux desktop does, behind the
    /// shared recording frame sink.
    /// </summary>
    private sealed class ImportingFrameSink
    {
        private readonly LinuxSharedFrame _importer;
        private readonly ImportStats _stats;
        private bool _firstSeen;

        private ImportingFrameSink(LinuxSharedFrame importer, ImportStats stats)
        {
            _importer = importer;
            _stats = stats;
        }

        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1031", Justification = "A native Chromium callback cannot propagate a managed exception; the fixture rethrows it from its pump loop.")]
        public void OnAcceleratedFrame(Handle frame, CefColorType format, int width, int height, int visibleX, int visibleY, int visibleWidth, int visibleHeight, bool popup)
        {
            if (popup)
            {
                return;
            }

            if (!frame.TryValue<DmaBuffer>(out DmaBuffer? buffer))
            {
                _stats.Failure ??= new InvalidOperationException("The browser frame is not a Linux DMA-BUF.");
                return;
            }

            // GPU run 46193280658 ended in SIGSEGV (exit 139) right after "browser started" with no frame counted; these
            // stages show whether the crash precedes CEF's first frame, is inside DENICE's import, or follows it.
            bool first = !_firstSeen;
            if (first)
            {
                _firstSeen = true;
                FixtureChildProcess.Stage(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"first frame callback {width}x{height}, format {(int)format}, planes {buffer.Planes.Length}, modifier 0x{buffer.Modifier:X}"));
            }

            try
            {
                if (_stats.Picture is not { } picture || picture.Width != width || picture.Height != height)
                {
                    GpuTexture made = _importer.CreatePicture(width, height);
                    if (_stats.Picture is { } replaced)
                    {
                        LinuxSharedFrame.DeletePicture(replaced);
                    }

                    _stats.Picture = picture = made;
                }

                _importer.Copy(buffer, format, picture);
                if (first)
                {
                    FixtureChildProcess.Stage("first frame imported");
                }

                _stats.Imports++;
                _stats.LastWidth = width;
                _stats.LastHeight = height;
                _stats.LastFormat = (int)format;
                _stats.LastPlanes = buffer.Planes.Length;
                _stats.LastModifier = buffer.Modifier;
            }
            catch (Exception error)
            {
                _stats.Failure ??= error;
            }
        }

        internal static IPlatformBrowserFrameSink Create(LinuxSharedFrame importer, ImportStats stats) => RecordingFrameSink.Create(new FrameLog(), new ImportingFrameSink(importer, stats).OnAcceleratedFrame);
    }
}
