// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using System.Runtime.InteropServices;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.MacOS.Native;
using Denice.CrossPlatform.MacOS.Native.Hardware.Desktop;
using SkiaSharp;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The GPU frame signal probe: proves, on the fixture child's real Metal device, the GPU primitives two threads use to
/// hand pictures over — a second command queue with its own Skia context (the import side), owned pictures, and a shared
/// event whose value is read instead of a completion handler. A second thread plays the main thread's import role; the
/// fixture child's main thread plays the frames thread's draw role. It writes the device name, the native objects and
/// every measured time to the fixture log as evidence, and throws on any failed expectation.
/// </summary>
public sealed partial class DesktopExecutionTests
{
    /// <summary>The frame signal probe's scenario name, which the fixture child's Main dispatches.</summary>
    private const string FrameSignalScenario = "frame-signal";

    private const int FrameSignalPictureSize = 256;
    private const int FrameSignalHeavySize = 2048;
    private const int FrameSignalHeavyDraws = 60;
    private const ulong FrameSignalCount = 60;

    // A draw-side job shorter than this cannot show whether the import waited for it.
    private static readonly TimeSpan FrameSignalJudgedJob = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan FrameSignalBound = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan FrameSignalPoll = TimeSpan.FromMilliseconds(1);

    /// <summary>
    /// Runs the frame signal probe in a fixture child and expects it to pass; the child's log carries the evidence: the
    /// device name, the native objects and every measured time.
    /// </summary>
    /// <returns>The fixture run.</returns>
    // GPU: the real Metal device. Only the osx-arm64 leg runs it until Intel Mac GPU hardware exists.
    [Fact]
    [Trait("Category", "GpuHardware")]
    public Task ASecondQueueAndASharedEventHandAPictureBetweenTwoThreads() => NativeDesktopCompletesWithRenderedContent(FrameSignalScenario);

    /// <summary>Runs the frame signal probe on the fixture child's main thread.</summary>
    /// <param name="stage">Writes a progress marker.</param>
    private static void RunFrameSignalProbe(Action<string> stage)
    {
        IAppKitApplication cocoa = ServiceLookup.Get<IAppKitApplication>();
        cocoa.Start();
        Handle pool = cocoa.CreatePool();
        IMetalWindow gpu = ServiceLookup.Get<IMetalWindow>();
        Handle window = gpu.Open("DENICE frame signal probe", FrameSignalPictureSize, FrameSignalPictureSize);
        try
        {
            stage("window open");
            ProbeImportSide(window, stage);
        }
        finally
        {
            gpu.Close(window);
            cocoa.ReleasePool(pool);
        }
    }

    private static void ProbeImportSide(Handle window, Action<string> stage)
    {
        IMetalWindow gpu = ServiceLookup.Get<IMetalWindow>();
        FrameSignalLog($"Metal device: {ServiceLookup.Get<IMetalRendererProbe>().Read().GpuName}");
        Handle import = gpu.OpenImport(window);
        try
        {
            MetalImportState opened = ((MetalImport)import).Value;
            FrameSignalLog($"Import queue: {FrameSignalPresence(opened.Queue)}; import Skia context: {opened.Context is not null}.");
            Assert.False(opened.Queue.IsInvalid, "The device must give a second command queue.");
            Assert.NotNull(opened.Context);
            stage("import side open");
            ProbePictures(window, import, stage);
        }
        finally
        {
            gpu.CloseImport(import);
        }
    }

    private static void ProbePictures(Handle window, Handle import, Action<string> stage)
    {
        IMetalWindow gpu = ServiceLookup.Get<IMetalWindow>();
        MetalPicture first = gpu.CreatePicture(window, FrameSignalPictureSize, FrameSignalPictureSize);
        try
        {
            MetalPicture second = gpu.CreatePicture(window, FrameSignalPictureSize, FrameSignalPictureSize);
            try
            {
                Handle signal = gpu.CreateSignal(window);
                try
                {
                    RetainedObject sharedEvent = ((MetalSignal)signal).Value.Event;
                    FrameSignalLog($"Pictures: {FrameSignalPresence(first.Texture)}, {FrameSignalPresence(second.Texture)}; shared event: {FrameSignalPresence(sharedEvent)}.");
                    Assert.False(first.Texture.IsInvalid || second.Texture.IsInvalid, "The device must create both picture textures.");
                    Assert.False(sharedEvent.IsInvalid, "The device must create a shared event.");
                    stage("pictures and shared event created");
                    ProbeHandOver(window, import, first, signal, stage);
                    ProbeIndependentWait(window, import, second, stage);
                }
                finally
                {
                    gpu.ReleaseSignal(signal);
                }
            }
            finally
            {
                gpu.ReleasePicture(second);
            }
        }
        finally
        {
            gpu.ReleasePicture(first);
        }
    }

    /// <summary>
    /// The import thread clears the picture red and waits for its own copy; the draw thread then reads it on its own
    /// context, and signals 1..N after draw work, which the import thread sees reach N.
    /// </summary>
    private static void ProbeHandOver(Handle window, Handle import, MetalPicture picture, Handle signal, Action<string> stage)
    {
        IMetalWindow gpu = ServiceLookup.Get<IMetalWindow>();
        TimeProvider clock = ServiceLookup.Get<TimeProvider>();
        Timing idle = OnImportThread(() => TimedImport(import, picture, SKColors.Red));
        FrameSignalLog($"Import into an idle GPU took {FrameSignalMilliseconds(idle.End - idle.Start)}.");
        stage("picture imported red");

        using SKSurface target = gpu.CreateSurface(window, FrameSignalPictureSize, FrameSignalPictureSize);
        AssertColor(window, picture, target, SKColors.Red);
        stage("picture read red on the draw context");

        ulong initial = gpu.SignaledValue(signal);
        FrameSignalLog($"Shared event value before any signal: {initial}.");
        Assert.Equal(0UL, initial);
        Task<Observation> watcher = Task.Factory.StartNew(() => WatchSignal(signal, FrameSignalCount), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        long started = clock.GetTimestamp();
        for (ulong value = 1; value <= FrameSignalCount; value++)
        {
            using (SKImage image = gpu.WrapPicture(window, picture))
            {
                target.Canvas.DrawImage(image, 0, 0, SKSamplingOptions.Default);
            }

            target.Flush(true, false);
            gpu.Signal(window, signal, value);
        }

        TimeSpan submitted = clock.GetElapsedTime(started);
        Observation seen = watcher.WaitAsync(FrameSignalBound, clock).GetAwaiter().GetResult();
        FrameSignalLog($"Signalled 1..{FrameSignalCount} after draw work in {FrameSignalMilliseconds(submitted)} without waiting; the other thread saw {seen.Value} after {FrameSignalMilliseconds(seen.End)} over {seen.Reads} reads, never going back: {seen.Monotonic}.");
        Assert.Equal(FrameSignalCount, seen.Value);
        Assert.True(seen.Monotonic, "The shared event's value must never go back.");
        stage("shared event reached the last value");
    }

    /// <summary>
    /// Queues a long job on the draw context without waiting, then times an import on the import thread while it runs, and
    /// logs whether the import waited for it. It is measured, not asserted: CI's paravirtual Metal GPU runs the two queues
    /// one after the other (run 47563989507), and the design promises no overlap for the main thread's copy, only that the
    /// frames thread and the recording never wait for it (coordinator's ruling on option A, 2026-12-05).
    /// </summary>
    private static void ProbeIndependentWait(Handle window, Handle import, MetalPicture picture, Action<string> stage)
    {
        IMetalWindow gpu = ServiceLookup.Get<IMetalWindow>();
        TimeProvider clock = ServiceLookup.Get<TimeProvider>();
        using SKSurface heavy = gpu.CreateSurface(window, FrameSignalHeavySize, FrameSignalHeavySize);
        using SKShader noise = SKShader.CreatePerlinNoiseTurbulence(0.01f, 0.01f, 4, 0);
        using var paint = new SKPaint { Shader = noise, Color = SKColors.White.WithAlpha(128) };
        for (int i = 0; i < FrameSignalHeavyDraws; i++)
        {
            heavy.Canvas.DrawRect(0, 0, FrameSignalHeavySize, FrameSignalHeavySize, paint);
        }

        long queued = clock.GetTimestamp();
        heavy.Flush(true, false);
        Task<Timing> importing = Task.Factory.StartNew(() => TimedImport(import, picture, SKColors.Blue, queued), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        gpu.WaitForGpu(window);
        TimeSpan drained = clock.GetElapsedTime(queued);
        Timing timing = importing.WaitAsync(FrameSignalBound, clock).GetAwaiter().GetResult();
        FrameSignalLog($"Draw job ({FrameSignalHeavyDraws} turbulence fills of {FrameSignalHeavySize}x{FrameSignalHeavySize}) finished {FrameSignalMilliseconds(drained)} after it was queued; the import started {FrameSignalMilliseconds(timing.Start)} and finished {FrameSignalMilliseconds(timing.End)} after it, taking {FrameSignalMilliseconds(timing.End - timing.Start)}.");
        if (drained >= FrameSignalJudgedJob)
        {
            FrameSignalLog($"Import waited for the draw job: {(timing.End < drained ? "no" : "yes")}.");
        }
        else
        {
            FrameSignalLog($"Draw job shorter than {FrameSignalMilliseconds(FrameSignalJudgedJob)}: the import's independence is not judged.");
        }

        stage("import timed against a long draw job");
        using SKSurface target = gpu.CreateSurface(window, FrameSignalPictureSize, FrameSignalPictureSize);
        AssertColor(window, picture, target, SKColors.Blue);
    }

    private static Timing TimedImport(Handle import, MetalPicture picture, SKColor color) => TimedImport(import, picture, color, ServiceLookup.Get<TimeProvider>().GetTimestamp());

    // Runs on the import thread, in its own autorelease pool: clears the picture and waits for the import side's own work.
    private static Timing TimedImport(Handle import, MetalPicture picture, SKColor color, long origin)
    {
        TimeProvider clock = ServiceLookup.Get<TimeProvider>();
        IAppKitApplication cocoa = ServiceLookup.Get<IAppKitApplication>();
        Handle pool = cocoa.CreatePool();
        try
        {
            TimeSpan start = clock.GetElapsedTime(origin);
            ServiceLookup.Get<IMetalWindow>().DrawToPicture(import, picture, canvas => canvas.Clear(color));
            return new Timing(start, clock.GetElapsedTime(origin));
        }
        finally
        {
            cocoa.ReleasePool(pool);
        }
    }

    private static Timing OnImportThread(Func<Timing> import) =>
        Task.Factory.StartNew(import, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).WaitAsync(FrameSignalBound, ServiceLookup.Get<TimeProvider>()).GetAwaiter().GetResult();

    // Runs on the import thread: polls the shared event without waiting on the GPU until it reaches the last value.
    private static Observation WatchSignal(Handle signal, ulong last)
    {
        TimeProvider clock = ServiceLookup.Get<TimeProvider>();
        IMetalWindow gpu = ServiceLookup.Get<IMetalWindow>();
        long started = clock.GetTimestamp();
        ulong previous = 0;
        bool monotonic = true;
        int reads = 0;
        while (clock.GetElapsedTime(started) < FrameSignalBound)
        {
            ulong value = gpu.SignaledValue(signal);
            reads++;
            monotonic &= value >= previous;
            previous = value;
            if (value >= last)
            {
                break;
            }

            Task.Delay(FrameSignalPoll, clock).GetAwaiter().GetResult();
        }

        return new Observation(previous, clock.GetElapsedTime(started), reads, monotonic);
    }

    // On the draw context: draws the picture into the target and reads its centre back.
    private static void AssertColor(Handle window, MetalPicture picture, SKSurface target, SKColor expected)
    {
        using (SKImage image = ServiceLookup.Get<IMetalWindow>().WrapPicture(window, picture))
        {
            target.Canvas.Clear(SKColors.Transparent);
            target.Canvas.DrawImage(image, 0, 0, SKSamplingOptions.Default);
        }

        using var pixels = new SKBitmap(new SKImageInfo(FrameSignalPictureSize, FrameSignalPictureSize, SKColorType.Bgra8888, SKAlphaType.Premul));
        Assert.True(target.ReadPixels(pixels.Info, pixels.GetPixels(), pixels.RowBytes, 0, 0), "The draw context must read the target back.");
        SKColor centre = pixels.GetPixel(FrameSignalPictureSize / 2, FrameSignalPictureSize / 2);
        FrameSignalLog($"Picture read on the draw context: {centre}, expected {expected}.");
        Assert.Equal(expected, centre);
    }

    private static string FrameSignalPresence(RetainedObject value) => value.IsInvalid ? "null" : "non-null";

    private static string FrameSignalMilliseconds(TimeSpan value) => value.TotalMilliseconds.ToString("F1", CultureInfo.InvariantCulture) + " ms";

    private static void FrameSignalLog(string line) => ServiceLookup.Get<IConsole>().WriteLine("Frame signal probe: " + line);

    /// <summary>When an import started and finished, measured from a common origin.</summary>
    /// <param name="Start">When it started.</param>
    /// <param name="End">When it finished.</param>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Timing(TimeSpan Start, TimeSpan End);

    /// <summary>What the watching thread saw of the shared event.</summary>
    /// <param name="Value">The last value read.</param>
    /// <param name="End">When it was read, from the start of watching.</param>
    /// <param name="Reads">How many reads it took.</param>
    /// <param name="Monotonic">Whether the value never went back.</param>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Observation(ulong Value, TimeSpan End, int Reads, bool Monotonic);
}
