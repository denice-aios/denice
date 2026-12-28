// Copyright (c) Denice.ai. All rights reserved.

using System.Diagnostics.CodeAnalysis;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.Failures;
using Denice.CrossPlatform.Windows.Desktop;
using Denice.CrossPlatform.Windows.Native.Hardware.Desktop;
using Denice.CrossPlatform.Windows.Native.Hardware.Recording;
using Denice.CrossPlatform.Windows.Recording;
using Denice.Desktop.Frames;
using Denice.Desktop.Recording;
using Denice.TestHelpers;
using Microsoft.Extensions.Time.Testing;
using SkiaSharp;
using Xunit;
using Xunit.Abstractions;

namespace Denice.CrossPlatform.Tests;

/// <summary>Windows callback lifetime tests and opt-in hardware composition and encoding fixtures.</summary>
[Collection(CefFixtures.Name)]
public sealed partial class DesktopGpuTests
{
    // Fails at random on win-arm64 (refcount 2, expected 1); still runs and gates (Tim: "IF it randomly FAILS it get's the tag.").
    // No signature that only this cause's failure carries is known yet, so it carries the Unstable traits without an
    // UnstableAttribute: it is never rerun.
    private const string AllocatorCleanupRandomRefCount = "issue #100 random refcount on win-arm64 https://github.com/denice-aios/denice/issues/100";

    private static readonly TimeSpan KeeperPeriod = TimeSpan.FromMilliseconds(100);

    private readonly ITestOutputHelper _output;

    /// <summary>Initializes a new instance of the <see cref="DesktopGpuTests"/> class.</summary>
    /// <param name="output">The test evidence output.</param>
    public DesktopGpuTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void AllocatorCleanupWaitsForNativeReleaseAfterInvoke()
    {
        // The keeper's checks run as the test advances its clock; the native reference count alone decides.
        var clock = new FakeTimeProvider();
        var failures = new FakeReleaseFailures();
        using TestLayer t = TestLookup.Begin(Unfaked.Fail).Use<TimeProvider>(clock).Use<INativeReleaseFailures>(failures);
        var slots = new VideoSampleSlots(1);
        slots.Written(0);
        var callback = new SampleRelease(slots, 0);
        Assert.Equal(2u, callback.AddRef());
        var keeper = new NativeReleaseKeeper();
        keeper.Keep(callback);
        clock.Advance(KeeperPeriod);
        Assert.True(callback.Invoke(null!).Success);
        Assert.Equal(0, slots.Held(0));
        clock.Advance(KeeperPeriod);
        Assert.Equal(1u, callback.Release());
        clock.Advance(KeeperPeriod);

        // Disposed by now: nothing is left for the keeper to report at shutdown.
        keeper.Dispose();
        Assert.Empty(failures.Reports);
        Assert.False(callback.Invoke(null!).Success);
    }

    [Fact]
    [Trait(UnstableTraitDiscoverer.Trait, UnstableTraitDiscoverer.Unstable)]
    [Trait(UnstableTraitDiscoverer.CauseTrait, AllocatorCleanupRandomRefCount)]
    [SuppressMessage("CodeQuality", "S1215", Justification = "This regression must force collection to detect a native callback retained only by a weak GCHandle.")]
    public void AllocatorCleanupRootsCallbackUntilNativeOwnershipEnds()
    {
        // The keeper's checks run as the test advances its clock; the native reference count alone decides.
        var clock = new FakeTimeProvider();
        var failures = new FakeReleaseFailures();
        using TestLayer t = TestLookup.Begin(Unfaked.Fail).Use<TimeProvider>(clock).Use<INativeReleaseFailures>(failures);
        var keeper = new NativeReleaseKeeper();
        KeepDetached(keeper, out VideoSampleSlots slots, out WeakReference<SampleRelease> reference);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.True(reference.TryGetTarget(out SampleRelease? callback));
        Assert.True(callback.Invoke(null!).Success);
        Assert.Equal(0, slots.Held(0));
        Assert.Equal(1u, callback.Release());
        clock.Advance(KeeperPeriod);

        // Disposed by now: nothing is left for the keeper to report at shutdown.
        keeper.Dispose();
        Assert.Empty(failures.Reports);
    }

    [Fact]
    [Trait("Category", "GpuHardware")]
    public void HardwareEncoderDecodesFramesWithCorrectOrientationAndTimes()
    {
        // The encoder records the registered window's compositor: the platform is registered fresh on this test's layer,
        // so the window and encoder it opens are this test's. A hardware fixture measures real time on the real clock.
        using TestLayer t = TestLookup.BeginReal();
        t.Register(PlatformServices.Register);
        TimeProvider clock = ServiceLookup.Get<TimeProvider>();
        string path = HardwareArtifact(_output, "hardware.mp4");
        using (WindowsDesktopWindow window = ServiceLookup.Get<WindowsDesktopWindow>())
        {
            window.Open(256, 256, new CallbackFailures());
            window.BeginDrawing();
            WindowsGpuContext context = window.Gpu;

            // The recording runs through the shared pipeline on this test's thread, the frames thread: each capture is
            // submitted without waiting and signalled on the window after it, as the core does, and handed to the encoder
            // once the signal passes it. Each captured frame waits for a free encoder sample; slots 50 to 58 are missed, so
            // frame 49 stays on screen until frame 59, with no copy.
            RecordingPipeline pipeline = RecordingPipeline.Create();
            IVideoEncoder encoder = ServiceLookup.Get<IVideoEncoder>();
            _ = pipeline.Start(
                () =>
                {
                    encoder.Start(path, new SKSizeI(256, 256), FrameClock.DefaultFramesPerSecond);
                    return encoder;
                },
                _ => { });
            DrawRecordingPattern(context, bottomRight: false);
            for (int frame = 0; frame < 50; frame++)
            {
                if (frame == 30)
                {
                    DrawRecordingPattern(context, bottomRight: true);
                }

                WaitUntilReady(pipeline, encoder, clock);
                pipeline.RecordFrame(frame);
                window.SignalFrame(frame);
            }

            WaitUntilReady(pipeline, encoder, clock);
            pipeline.RecordFrame(59);
            window.SignalFrame(59);
            pipeline.StopIntake();
            pipeline.Finish();
            window.EndDrawing();
            RecordingAssert.NoError(pipeline.RecordingError);
            Assert.Equal(51, pipeline.AcceptedFrames);
            Assert.False(string.IsNullOrEmpty(pipeline.EncoderName));
            _output.WriteLine($"Hardware H.264 encoder: {pipeline.EncoderName}. Encoded {pipeline.AcceptedFrames} samples from two distinct patterns, the last after nine missed slots.");
        }

        AssertDecodedRecording(path);
    }

    [Fact]
    [Trait("Category", "GpuHardware")]
    public void HardwareEncoderKeepsUnevenFrameTimes()
    {
        // Media Foundation's hardware H.264 encoder and MP4 sink writer, fed only captured frames at uneven slots
        // (UnevenFrameTimesProof).
        using TestLayer t = TestLookup.BeginReal();
        t.Register(PlatformServices.Register);
        string path = HardwareArtifact(_output, "windows-uneven-frame-times.mp4");
        using (WindowsDesktopWindow window = ServiceLookup.Get<WindowsDesktopWindow>())
        {
            window.Open(256, 256, new CallbackFailures());
            window.BeginDrawing();
            WindowsGpuContext context = window.Gpu;
            IVideoEncoder encoder = ServiceLookup.Get<IVideoEncoder>();
            encoder.Start(path, new SKSizeI(256, 256), FrameClock.DefaultFramesPerSecond);

            UnevenFrameTimesProof.Record(encoder, frame => DrawRecordingPattern(context, bottomRight: frame % 2 == 1), () => window.PumpEvents(SceneFit.FollowsWindow), ServiceLookup.Get<TimeProvider>());
            window.EndDrawing();
        }

        UnevenFrameTimesProof.AssertTimes(path, _output);
    }

    // GpuFormat is internal, so this public theory takes the member's name: each case shows as textureFormat: "Rgba8"
    // (an int showed as 1), the name eng/windows/read-sandbox-result.ps1 requires once each.
    [Theory]
    [InlineData(nameof(GpuFormat.Rgba8), SKColorType.Rgba8888)]
    [InlineData(nameof(GpuFormat.Bgra8), SKColorType.Bgra8888)]
    [Trait("Category", "GpuHardware")]
    public void ImportedTexturePreservesColorAndOrientation(string textureFormat, SKColorType colorType)
    {
        GpuFormat format = Enum.Parse<GpuFormat>(textureFormat);
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        using var window = WindowsWindow.Create(64, 64);
        using var context = WindowsGpuContext.Create();
        context.AttachWindow(window.Handle);
        using SKBitmap pattern = CornerPattern(colorType);
        Handle texture = ServiceLookup.Get<IGpuDevice>().CreateTexture(context.Device, 8, 8, format, GpuTextureUse.ShaderResource | GpuTextureUse.RenderTarget, pattern.GetPixels(), (uint)pattern.RowBytes);
        try
        {
            using SKSurface target = context.CreatePresentationTarget(64, 64);
            context.DrawTexture(texture, target.Canvas, new SKRect(0, 0, 8, 8), new SKRect(0, 0, 64, 64));
            AssertCornerColors(target, 64, 64);
        }
        finally
        {
            ServiceLookup.Get<IGpuTexture>().Release(texture);
        }

        SKSizeI size = window.GetClientSize();
        using (SKSurface target = context.CreateWindowTarget(size.Width, size.Height))
        {
            context.DrawTexture(context.Presentation, target.Canvas, new SKRect(0, 0, 64, 64), new SKRect(0, 0, size.Width, size.Height));
            AssertCornerColors(target, size.Width, size.Height);
            context.Present();
        }

        _output.WriteLine($"{format} imported with red/green/blue/yellow corners preserved through owned composition and window presentation.");
    }

    [Fact]
    [Trait("Category", "GpuHardware")]
    public void HardwareWindowSubmitsDistinctGpuFramesAndCloses()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        using var window = WindowsWindow.Create(SceneDrawing.Width, SceneDrawing.Height);
        var context = WindowsGpuContext.Create();
        using (context)
        {
            context.AttachWindow(window.Handle);
            using var scene = OrbScene.Create(context.CreateSurface);
            window.Pump(SceneFit.FollowsWindow);
            SKSizeI size = window.GetClientSize();
            Assert.True(size.Width > 0 && size.Height > 0);
            using SKBitmap first = DrawFrame(context, scene, size, 0);
            using SKBitmap second = DrawFrame(context, scene, size, 5);
            Assert.False(first.Bytes.AsSpan().SequenceEqual(second.Bytes));
            _output.WriteLine($"Hardware D3D11/ANGLE/Skia framebuffer contains distinct frames with successful Present calls at {size.Width}x{size.Height}; backend={context.SkiaBackend}.");
            _output.WriteLine(context.DescribeAdapter());
            _output.WriteLine("CEF texture import, audio and encoding were not exercised by this test.");
        }

        Assert.False(context.CleanupFailed);
        window.Dispose();
        Assert.False(window.IsOpen);
        Assert.False(window.CleanupFailed);
    }

    private static void KeepDetached(NativeReleaseKeeper keeper, out VideoSampleSlots slots, out WeakReference<SampleRelease> reference)
    {
        slots = new VideoSampleSlots(1);
        slots.Written(0);
        var callback = new SampleRelease(slots, 0);
        _ = callback.AddRef();
        reference = new WeakReference<SampleRelease>(callback);
        keeper.Keep(callback);
    }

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
        output.WriteLine($"Retained hardware encoder artifact: {path}");
        return path;
    }

    /// <summary>
    /// Waits as a caller of the pipeline must: each poll hands the encoder the captures whose copies have finished and drains
    /// the audio (<see cref="RecordingPipeline.IsReadyForFrame"/>), so Media Foundation gets the input it waits for before it
    /// releases a sample.
    /// </summary>
    private static void WaitUntilReady(RecordingPipeline pipeline, IVideoEncoder encoder, TimeProvider clock) =>
        PollUntil(pipeline.IsReadyForFrame, clock, TimeSpan.FromSeconds(30), () => "The hardware encoder did not release a GPU sample within 30 seconds: " + encoder.Readiness + ".");

    /// <summary>Yields until a condition holds, and fails once a time limit on the clock passes first.</summary>
    /// <param name="done">The condition, read once per turn.</param>
    /// <param name="clock">The clock the limit is measured on.</param>
    /// <param name="limit">The time limit.</param>
    /// <param name="failure">The failure message, made only when the limit passes.</param>
    private static void PollUntil(Func<bool> done, TimeProvider clock, TimeSpan limit, Func<string> failure)
    {
        long started = clock.GetTimestamp();
        while (!done())
        {
            if (clock.GetElapsedTime(started) >= limit)
            {
                Assert.Fail(failure());
            }

            Thread.Yield();
        }
    }

    /// <summary>Makes the 8x8 pattern whose red, green, blue and yellow quarters show colour and orientation.</summary>
    /// <param name="colorType">The pixel layout.</param>
    /// <returns>The caller-owned pattern.</returns>
    private static SKBitmap CornerPattern(SKColorType colorType)
    {
        var pattern = new SKBitmap(new SKImageInfo(8, 8, colorType, SKAlphaType.Premul));
        for (int y = 0; y < 8; y++)
        {
            for (int x = 0; x < 8; x++)
            {
                SKColor left = y < 4 ? SKColors.Red : SKColors.Blue;
                SKColor right = y < 4 ? SKColors.Lime : SKColors.Yellow;
                pattern.SetPixel(x, y, x < 4 ? left : right);
            }
        }

        return pattern;
    }

    private static void DrawRecordingPattern(WindowsGpuContext context, bool bottomRight)
    {
        using SKSurface target = context.CreatePresentationTarget(256, 256);
        target.Canvas.Clear(SKColors.Black);
        using var paint = new SKPaint { Color = SKColors.White };
        int offset = bottomRight ? 128 : 0;
        target.Canvas.DrawRect(offset, offset, 128, 128, paint);
        target.Flush();
        context.FlushAndWait();
    }

    private static void AssertDecodedRecording(string path)
    {
        // Slots 0 to 49, then 59: each sample at its own slot's time.
        long[] slots = [.. Enumerable.Range(0, 50).Select(slot => (long)slot), 59];
        int samples = 0;
        bool ended = WindowsRecordingDecoder.ReadVideo(path, (format, sample) =>
        {
            Assert.Equal(new DecodedVideoFormat(256, 256), format);
            Assert.True(samples < slots.Length, "Decoder returned more samples than frames were captured.");
            long expected = slots[samples] * 10_000_000L / 60;
            Assert.InRange(sample.Time, expected - 1, expected + 1);
            AssertDecodedPattern(sample.Data!, slots[samples] >= 30);
            samples++;
            return true;
        });

        Assert.True(ended, "Decoder did not reach end of stream.");
        Assert.Equal(slots.Length, samples);
    }

    private static void AssertDecodedPattern(byte[] pixels, bool bottomRight)
    {
        byte topLeft = pixels[(32 * 256) + 32];
        byte bottom = pixels[(224 * 256) + 224];
        Assert.InRange(bottomRight ? bottom : topLeft, 220, 245);
        Assert.InRange(bottomRight ? topLeft : bottom, 8, 28);
    }

    private static void AssertCornerColors(SKSurface target, int width, int height)
    {
        using var pixels = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        Assert.True(target.ReadPixels(pixels.Info, pixels.GetPixels(), pixels.RowBytes, 0, 0));
        Assert.Equal(SKColors.Red, pixels.GetPixel(width / 8, height / 8));
        Assert.Equal(SKColors.Lime, pixels.GetPixel(width * 7 / 8, height / 8));
        Assert.Equal(SKColors.Blue, pixels.GetPixel(width / 8, height * 7 / 8));
        Assert.Equal(SKColors.Yellow, pixels.GetPixel(width * 7 / 8, height * 7 / 8));
    }

    private static SKBitmap DrawFrame(WindowsGpuContext context, OrbScene scene, SKSizeI size, double seconds)
    {
        using SKSurface target = context.CreateWindowTarget(size.Width, size.Height);
        SKCanvas canvas = target.Canvas;
        canvas.Clear(SKColors.Black);
        scene.Draw(canvas, seconds, CenteredOrbSlot.In(size), OrbPose.AtRest(OrbLook.Idle));
        target.Flush();
        context.FlushAndWait();
        var pixels = new SKBitmap(new SKImageInfo(size.Width, size.Height, SKColorType.Rgba8888, SKAlphaType.Premul));
        if (!target.ReadPixels(pixels.Info, pixels.GetPixels(), pixels.RowBytes, 0, 0))
        {
            pixels.Dispose();
            throw new InvalidOperationException("GPU validation readback failed.");
        }

        context.Present();
        return pixels;
    }
}
