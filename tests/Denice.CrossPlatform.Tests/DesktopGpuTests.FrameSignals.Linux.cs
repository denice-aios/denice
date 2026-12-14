// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.Failures;
using Denice.CrossPlatform.Linux.Desktop;
using Denice.CrossPlatform.Linux.Native.Hardware.Desktop;
using Denice.CrossPlatform.Linux.Native.Hardware.Recording;
using Denice.CrossPlatform.Linux.Recording;
using Denice.TestHelpers;
using SkiaSharp;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The two Linux facts the frame-ownership redesign rests on, proved on the CI GPU before it is built: a second EGL context
/// in the window context's share group, current on its own thread with no surface (or a 1x1 pbuffer where the display
/// lacks EGL_KHR_surfaceless_context), writes a picture the window context then reads, and the two contexts signal each
/// other with GL fences; and CUDA's map on a stream orders the recording copy after the window's GL work with only a
/// glFlush, a CUDA event saying when the copy is done. The CI log carries the driver, the extension facts and the timings.
/// </summary>
public sealed partial class DesktopGpuTests
{
    private const string SurfacelessExtension = "EGL_KHR_surfaceless_context";
    private const int SignalWidth = 320;
    private const int SignalHeight = 240;
    private const uint FramebufferComplete = 0x8CD5;
    private const ulong FenceWaitNanoseconds = 1_000_000_000;
    private const int CudaNotReady = 600;
    private const int OrderedFrames = 8;
    private const int TranslucentLayers = 300;

    /// <summary>The longest a fence or a CUDA event is polled before the fixture fails.</summary>
    private static readonly TimeSpan SignalLimit = TimeSpan.FromSeconds(5);

    /// <summary>
    /// The import context (risk: a second EGL context without a window surface): created in the window context's share
    /// group, current on its own thread, it writes two pictures in turn, each waited on with its own GL fence, and the
    /// window context reads each one; the window's frame fence is then polled from the import context without waiting.
    /// </summary>
    [Fact]
    [Trait("Category", "GpuHardware")]
    public void ASharedContextOnItsOwnThreadWritesPicturesTheWindowContextReadsAndFencesPassBothWays()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        using var graphics = LinuxGpuContext.Create(SignalWidth, SignalHeight, new CallbackFailures());
        LogGpu(graphics);
        bool surfaceless = LinuxGpuContext.HasExtension(graphics.Extensions, SurfacelessExtension);
        _output.WriteLine(surfaceless
            ? "Import context: surfaceless (EGL_NO_SURFACE), the display advertises " + SurfacelessExtension + "."
            : "Import context: on a 1x1 pbuffer, the display does not advertise " + SurfacelessExtension + ".");
        Handle? shared = graphics.Egl.CreateImportContext();
        Assert.True(shared is not null, EglFailure(graphics, "create the context sharing the window context's objects"));
        using (var import = new DedicatedThread("import GL context"))
        {
            GpuTexture picture = import.Run(() => StartImportContext(graphics, shared, surfaceless));
            try
            {
                foreach (SKColor color in (SKColor[])[new SKColor(0xE0, 0x30, 0x40), new SKColor(0x20, 0xC0, 0x90)])
                {
                    ImportWrite write = import.Run(() => WriteAndWait(graphics, picture, color));
                    _output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Import wrote {color} on its own thread: framebuffer status 0x{write.FramebufferStatus:X4}, zero-timeout poll {write.Poll}, bounded wait {write.Wait} after {write.Took.TotalMilliseconds:F3} ms, GL error 0x{write.GlError:X4}."));
                    Assert.Equal(FramebufferComplete, write.FramebufferStatus);
                    Assert.Contains(write.Wait, (GlSyncWait[])[GlSyncWait.AlreadySignaled, GlSyncWait.ConditionSatisfied]);
                    Assert.Equal(0u, write.GlError);

                    Handle frameFence = ReadPictureAndPresent(graphics, picture, color);
                    FencePoll poll = import.Run(() => PollFence(graphics, frameFence));
                    _output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Window frame fence seen from the import context: first poll {poll.First}, passed after {poll.Polls} zero-timeout polls in {poll.Took.TotalMilliseconds:F3} ms ({poll.Last})."));
                    Assert.Contains(poll.Last, (GlSyncWait[])[GlSyncWait.AlreadySignaled, GlSyncWait.ConditionSatisfied]);
                }
            }
            finally
            {
                Assert.True(import.Run(() => ReleaseImportContext(graphics, picture)), EglFailure(graphics, "release the import context"));
            }
        }

        if (!surfaceless)
        {
            Assert.True(graphics.Egl.DestroyImportPbuffer(shared), EglFailure(graphics, "destroy the import context's pbuffer"));
        }

        Assert.True(graphics.Egl.DestroyImportContext(shared), EglFailure(graphics, "destroy the import context"));
        graphics.Dispose();
        Assert.False(graphics.CleanupFailed);
    }

    /// <summary>
    /// The recording copy (risk: CUDA's map orders the copy against GL without a full GPU finish): every frame is drawn
    /// with only a flush, mapped and copied on a CUDA stream, and read back once its CUDA event reports the copy done.
    /// </summary>
    [Fact]
    [Trait("Category", "GpuHardware")]
    public void CudaMapOnAStreamOrdersEachRecordingCopyAfterTheWindowsGlWorkWithoutAGlFinish()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        ServiceLookup.Get<IGstMedia>().Initialize(ServiceLookup.Get<IEnvironment>().GetBaseDirectory());
        using var graphics = LinuxGpuContext.Create(SignalWidth, SignalHeight, new CallbackFailures());
        LogGpu(graphics);
        using LinuxCudaContext cuda = LinuxCudaContext.Create(graphics);

        // A pitch-aligned recording size first, then one whose row pitch (5464 bytes) is not: cuMemcpy2DAsync documents that
        // array-to-device copies may fail for pitches cuMemAllocPitch did not choose.
        CopyEachFrameInOrder(graphics, cuda, 1920, 1080);
        CopyEachFrameInOrder(graphics, cuda, 1366, 767);

        cuda.Dispose();
        graphics.Dispose();
        Assert.False(graphics.CleanupFailed);
    }

    /// <summary>On the import thread: gives the shared context its pbuffer when needed, makes it current and allocates the picture.</summary>
    /// <param name="graphics">The window's GPU context.</param>
    /// <param name="shared">The import context.</param>
    /// <param name="surfaceless">Whether the display supports a context current with no surface.</param>
    /// <returns>The picture, allocated on the import context.</returns>
    private static GpuTexture StartImportContext(LinuxGpuContext graphics, Handle shared, bool surfaceless)
    {
        if (!surfaceless)
        {
            Assert.True(graphics.Egl.CreateImportPbuffer(shared), EglFailure(graphics, "create the import context's 1x1 pbuffer"));
        }

        Assert.True(graphics.Egl.MakeImportCurrent(shared), EglFailure(graphics, "make the import context current on its own thread"));
        GpuTexture picture = graphics.Egl.CreateTexture(SignalWidth, SignalHeight);
        Assert.Equal(0u, graphics.Egl.GlError());
        Assert.NotEqual(0u, picture.Name);
        return picture;
    }

    /// <summary>On the import thread: clears the picture to a colour, fences it, polls the fence once and then waits on it.</summary>
    /// <param name="graphics">The window's GPU context.</param>
    /// <param name="picture">The picture.</param>
    /// <param name="color">The colour.</param>
    /// <returns>What the import context reported.</returns>
    private static ImportWrite WriteAndWait(LinuxGpuContext graphics, GpuTexture picture, SKColor color)
    {
        TimeProvider clock = ServiceLookup.Get<TimeProvider>();
        uint framebuffer = graphics.Egl.CreateFramebuffer(picture.Name);
        uint status = graphics.Egl.FramebufferStatus();
        graphics.Egl.Clear(color);
        Handle? fence = graphics.Egl.FenceSync();
        Assert.NotNull(fence);
        long started = clock.GetTimestamp();
        GlSyncWait poll = graphics.Egl.ClientWaitSync(fence, false, 0);
        GlSyncWait wait = graphics.Egl.ClientWaitSync(fence, true, FenceWaitNanoseconds);
        TimeSpan took = clock.GetElapsedTime(started);
        graphics.Egl.DeleteSync(fence);
        graphics.Egl.DeleteFramebuffer(framebuffer);
        return new ImportWrite(status, poll, wait, took, graphics.Egl.GlError());
    }

    /// <summary>On the import thread: polls the window's frame fence with a zero timeout until it passes, then deletes it.</summary>
    /// <param name="graphics">The window's GPU context.</param>
    /// <param name="fence">The window's frame fence.</param>
    /// <returns>How the fence looked from the import context.</returns>
    private static FencePoll PollFence(LinuxGpuContext graphics, Handle fence)
    {
        TimeProvider clock = ServiceLookup.Get<TimeProvider>();
        long started = clock.GetTimestamp();
        GlSyncWait first = graphics.Egl.ClientWaitSync(fence, false, 0);
        GlSyncWait last = first;
        int polls = 1;
        while (last == GlSyncWait.TimeoutExpired && clock.GetElapsedTime(started) < SignalLimit)
        {
            Thread.Yield();
            last = graphics.Egl.ClientWaitSync(fence, false, 0);
            polls++;
        }

        TimeSpan took = clock.GetElapsedTime(started);
        graphics.Egl.DeleteSync(fence);
        return new FencePoll(first, last, polls, took);
    }

    /// <summary>On the import thread: deletes the picture, completes the context's work and releases the context.</summary>
    /// <param name="graphics">The window's GPU context.</param>
    /// <param name="picture">The picture.</param>
    /// <returns>Whether EGL released the context.</returns>
    private static bool ReleaseImportContext(LinuxGpuContext graphics, GpuTexture picture)
    {
        graphics.Egl.DeleteOwnedTexture(picture);
        graphics.Egl.Finish();
        return graphics.Egl.ReleaseCurrent();
    }

    /// <summary>
    /// On the window context's thread: reads the picture the import context wrote (wrapping it binds it again, as GL
    /// requires before a shared object's changes are seen), draws it into a presented frame and fences that frame.
    /// </summary>
    /// <param name="graphics">The window's GPU context.</param>
    /// <param name="picture">The picture.</param>
    /// <param name="color">The colour the import context wrote.</param>
    /// <returns>The frame's fence, submitted.</returns>
    private static Handle ReadPictureAndPresent(LinuxGpuContext graphics, GpuTexture picture, SKColor color)
    {
        graphics.MakeCurrent();
        using (SKImage image = graphics.Egl.WrapTexture(picture.Name, SignalWidth, SignalHeight) ?? throw new InvalidOperationException("Skia could not wrap the import context's picture."))
        using (var pixels = new SKBitmap(new SKImageInfo(SignalWidth, SignalHeight, SKColorType.Rgba8888, SKAlphaType.Premul)))
        {
            Assert.True(image.ReadPixels(pixels.Info, pixels.GetPixels(), pixels.RowBytes, 0, 0), "The window context could not read the import context's picture.");
            AssertUniform(pixels.Bytes, SignalWidth, SignalHeight, 0, color, "the picture written on the import context");
            using SKSurface target = graphics.CreateWindowTarget();
            target.Canvas.DrawImage(image, 0, 0, SKSamplingOptions.Default);
            target.Flush();
        }

        graphics.Present();
        Handle? fence = graphics.Egl.FenceSync();
        Assert.NotNull(fence);

        // The fence is polled from the other context, which cannot flush this one: the frame's work is submitted here.
        graphics.Egl.Flush();
        return fence;
    }

    /// <summary>
    /// Clears to black, blends many translucent full-texture layers (GPU work still running when CUDA maps), then fills all
    /// but a one-pixel border with the frame's opaque colour, which Skia cannot turn into a clear that drops the layers.
    /// </summary>
    /// <param name="canvas">The recorded texture's canvas.</param>
    /// <param name="width">The pixel width.</param>
    /// <param name="height">The pixel height.</param>
    /// <param name="color">The frame's colour.</param>
    /// <param name="frame">The frame number, which varies the layers.</param>
    private static void DrawHeavyFrame(SKCanvas canvas, int width, int height, SKColor color, int frame)
    {
        canvas.Clear(SKColors.Black);
        using var paint = new SKPaint { IsAntialias = false };
        for (int layer = 0; layer < TranslucentLayers; layer++)
        {
            paint.Color = new SKColor((byte)(((layer * 37) + frame) & 0xFF), (byte)((layer * 91) & 0xFF), (byte)((layer * 53) & 0xFF), 0x20);
            canvas.DrawRect(0, 0, width, height, paint);
        }

        paint.Color = color;
        canvas.DrawRect(1, 1, width - 2, height - 2, paint);
    }

    /// <summary>Asserts that every RGBA pixel inside a border holds one colour.</summary>
    /// <param name="pixels">The tightly packed RGBA pixels.</param>
    /// <param name="width">The pixel width.</param>
    /// <param name="height">The pixel height.</param>
    /// <param name="border">The border left unchecked, in pixels.</param>
    /// <param name="color">The colour.</param>
    /// <param name="what">What the pixels are, for the failure message.</param>
    private static void AssertUniform(byte[] pixels, int width, int height, int border, SKColor color, string what)
    {
        int mismatches = 0;
        string first = string.Empty;
        for (int y = border; y < height - border; y++)
        {
            for (int x = border; x < width - border; x++)
            {
                int at = ((y * width) + x) * 4;
                bool differs = pixels[at] != color.Red || pixels[at + 1] != color.Green || pixels[at + 2] != color.Blue || pixels[at + 3] != color.Alpha;
                if (differs && mismatches == 0)
                {
                    first = string.Create(CultureInfo.InvariantCulture, $" First at ({x}, {y}): {pixels[at]},{pixels[at + 1]},{pixels[at + 2]},{pixels[at + 3]}.");
                }

                mismatches += differs ? 1 : 0;
            }
        }

        Assert.True(mismatches == 0, string.Create(CultureInfo.InvariantCulture, $"{mismatches} pixels of {what} are not {color}.{first}"));
    }

    /// <summary>Asserts that a CUDA call succeeded, naming the operation and its status.</summary>
    /// <param name="status">The CUDA status.</param>
    /// <param name="operation">The operation.</param>
    private static void RequireCuda(int status, string operation) =>
        Assert.True(status == 0, string.Create(CultureInfo.InvariantCulture, $"CUDA could not {operation}; driver status {status}."));

    /// <summary>Names a failed EGL operation and the current EGL error.</summary>
    /// <param name="graphics">The window's GPU context.</param>
    /// <param name="operation">The operation.</param>
    /// <returns>The failure message.</returns>
    private static string EglFailure(LinuxGpuContext graphics, string operation) =>
        string.Create(CultureInfo.InvariantCulture, $"EGL could not {operation}; error 0x{graphics.Egl.LastError:X4}.");

    /// <summary>
    /// Draws, copies and checks <see cref="OrderedFrames"/> frames of one size, each a different colour: Skia draws a heavy
    /// frame into the recorded texture and only flushes, then CUDA maps the texture on a stream, copies it asynchronously,
    /// unmaps it and records an event, which is polled until the copy is done. Every copy must hold that frame's colour.
    /// </summary>
    /// <param name="graphics">The window's GPU context, current on this thread.</param>
    /// <param name="cuda">The recording CUDA context on the window's device.</param>
    /// <param name="width">The pixel width.</param>
    /// <param name="height">The pixel height.</param>
    private void CopyEachFrameInOrder(LinuxGpuContext graphics, LinuxCudaContext cuda, int width, int height)
    {
        int busyAtMap = 0;
        graphics.MakeCurrent();
        using var texture = LinuxOwnedTexture.Create(graphics, width, height);
        Assert.True(ServiceLookup.Get<ICudaDriver>().Push(cuda.Context), "GStreamer could not push the recording CUDA context.");
        try
        {
            using var copy = new StreamCopy(texture.Texture, width, height);
            for (int frame = 0; frame < OrderedFrames; frame++)
            {
                SKColor color = new((byte)(30 + (27 * frame)), (byte)(200 - (23 * frame)), (byte)(90 + (19 * frame)));
                DrawHeavyFrame(texture.Surface.Canvas, width, height, color, frame);
                texture.Surface.Flush();
                graphics.Egl.FlushSkia();
                graphics.Egl.Flush();
                Handle fence = graphics.Egl.FenceSync() ?? throw new InvalidOperationException("GLES could not fence the recorded frame.");
                graphics.Egl.Flush();
                bool busyBeforeMap = graphics.Egl.ClientWaitSync(fence, false, 0) == GlSyncWait.TimeoutExpired;
                StreamCopyTiming timing = copy.Copy(ServiceLookup.Get<TimeProvider>(), () => graphics.Egl.ClientWaitSync(fence, false, 0) == GlSyncWait.TimeoutExpired);
                graphics.Egl.DeleteSync(fence);
                busyAtMap += busyBeforeMap ? 1 : 0;
                _output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{width}x{height} frame {frame} {color}: GL busy before map {busyBeforeMap}, map returned after {timing.MapTook.TotalMilliseconds:F3} ms, GL busy after map {timing.BusyAfterMap}, copy event done after {timing.Polls} polls, {timing.DoneAfter.TotalMilliseconds:F3} ms from map."));
                AssertUniform(copy.Host, width, height, 1, color, string.Create(CultureInfo.InvariantCulture, $"the CUDA copy of {width}x{height} frame {frame}"));
            }
        }
        finally
        {
            Assert.Equal(ServiceLookup.Get<ICudaDriver>().Handle(cuda.Context), ServiceLookup.Get<ICudaDriver>().Pop());
        }

        _output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{width}x{height}: GL work was still running when CUDA mapped in {busyAtMap} of {OrderedFrames} frames, and every copy held its own frame's colour."));
    }

    /// <summary>Logs the driver, the EGL extension facts and the window configuration's surface types.</summary>
    /// <param name="graphics">The window's GPU context.</param>
    private void LogGpu(LinuxGpuContext graphics)
    {
        _output.WriteLine("GL renderer: " + graphics.Renderer);
        _output.WriteLine("GL version: " + graphics.Egl.ReadVersion());
        _output.WriteLine("EGL client version: " + LinuxGpuContext.EglClientVersion);
        _output.WriteLine("EGL display extensions: " + graphics.Extensions);
        _output.WriteLine(SurfacelessExtension + ": " + LinuxGpuContext.HasExtension(graphics.Extensions, SurfacelessExtension).ToString(CultureInfo.InvariantCulture));
        Assert.True(graphics.Egl.ReadSurfaceTypes(out int surfaceTypes), EglFailure(graphics, "read the configuration's surface types"));
        _output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Window configuration EGL_SURFACE_TYPE: 0x{surfaceTypes:X4} (pbuffer {(surfaceTypes & 1) != 0})."));
    }

    /// <summary>What the import context reported for one write: the framebuffer, the fence poll and wait, and GL's error.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct ImportWrite(uint FramebufferStatus, GlSyncWait Poll, GlSyncWait Wait, TimeSpan Took, uint GlError);

    /// <summary>How a fence made on one context looked when polled from the other.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct FencePoll(GlSyncWait First, GlSyncWait Last, int Polls, TimeSpan Took);

    /// <summary>How one recording copy went: how long the map took, whether GL was busy after it, and the event polls.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct StreamCopyTiming(TimeSpan MapTook, bool BusyAfterMap, int Polls, TimeSpan DoneAfter);

    /// <summary>
    /// The design's recording copy for one texture size, on the current CUDA context: a non-blocking stream, a completion
    /// event, a tightly pitched device frame and the texture registered once; each copy maps, copies asynchronously and
    /// unmaps on the stream, records the event, polls it until the copy is done and reads the frame back to <see cref="Host"/>.
    /// </summary>
    private sealed class StreamCopy : IDisposable
    {
        private readonly nuint _pitch;
        private readonly int _height;
        private Handle? _stream;
        private Handle? _done;
        private ulong _device;
        private Handle? _resource;

        /// <summary>Initializes a new instance of the <see cref="StreamCopy"/> class, releasing what it made if a step fails.</summary>
        /// <param name="texture">The recorded texture's name.</param>
        /// <param name="width">The pixel width.</param>
        /// <param name="height">The pixel height.</param>
        internal StreamCopy(uint texture, int width, int height)
        {
            _pitch = checked((nuint)width * 4);
            _height = height;
            Host = new byte[checked((int)_pitch * height)];
            try
            {
                RequireCuda(ServiceLookup.Get<ICudaDriver>().CreateStream(out _stream), "create the copy stream");
                RequireCuda(ServiceLookup.Get<ICudaDriver>().CreateEvent(out _done), "create the copy event");
                RequireCuda(ServiceLookup.Get<ICudaDriver>().Allocate(out _device, (nuint)Host.Length), "allocate the device frame");
                RequireCuda(ServiceLookup.Get<ICudaDriver>().RegisterImage(out _resource, texture), "register the recorded texture");
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        /// <summary>Gets the last copy, read back as tightly packed RGBA.</summary>
        internal byte[] Host { get; }

        /// <summary>Releases whichever CUDA objects were made, in reverse order of creation.</summary>
        public void Dispose()
        {
            if (_resource is { } resource)
            {
                RequireCuda(ServiceLookup.Get<ICudaDriver>().Unregister(resource), "unregister the recorded texture");
                _resource = null;
            }

            if (_device != 0)
            {
                RequireCuda(ServiceLookup.Get<ICudaDriver>().Free(_device), "free the device frame");
                _device = 0;
            }

            if (_done is { } done)
            {
                RequireCuda(ServiceLookup.Get<ICudaDriver>().DestroyEvent(done), "destroy the copy event");
                _done = null;
            }

            if (_stream is { } stream)
            {
                RequireCuda(ServiceLookup.Get<ICudaDriver>().DestroyStream(stream), "destroy the copy stream");
                _stream = null;
            }
        }

        /// <summary>Copies the texture as it is once the GL work issued so far completes, without a GL finish.</summary>
        /// <param name="clock">The real clock the GPU fixture measures with, which bounds the event polling.</param>
        /// <param name="glBusy">Whether the frame's GL fence has not yet passed, asked right after the map returns.</param>
        /// <returns>How the copy went.</returns>
        internal StreamCopyTiming Copy(TimeProvider clock, Func<bool> glBusy)
        {
            Handle resource = _resource ?? throw new ObjectDisposedException(nameof(StreamCopy));
            Handle stream = _stream ?? throw new ObjectDisposedException(nameof(StreamCopy));
            Handle done = _done ?? throw new ObjectDisposedException(nameof(StreamCopy));
            long started = clock.GetTimestamp();
            RequireCuda(ServiceLookup.Get<ICudaDriver>().Map(resource, stream), "map the recorded texture on the stream");
            TimeSpan mapTook = clock.GetElapsedTime(started);
            bool busyAfterMap = glBusy();
            RequireCuda(ServiceLookup.Get<ICudaDriver>().MappedArray(out Handle? array, resource), "get the mapped array");
            RequireCuda(ServiceLookup.Get<ICudaDriver>().CopyArrayToDeviceAsync(array ?? throw new InvalidOperationException("CUDA returned no mapped array."), _device, _pitch, (nuint)_height, stream), "queue the copy on the stream");
            RequireCuda(ServiceLookup.Get<ICudaDriver>().Unmap(resource, stream), "unmap the recorded texture on the stream");
            RequireCuda(ServiceLookup.Get<ICudaDriver>().RecordEvent(done, stream), "record the copy event");
            int status = ServiceLookup.Get<ICudaDriver>().QueryEvent(done);
            int polls = 1;
            while (status == CudaNotReady && clock.GetElapsedTime(started) < SignalLimit)
            {
                Thread.Yield();
                status = ServiceLookup.Get<ICudaDriver>().QueryEvent(done);
                polls++;
            }

            TimeSpan doneAfter = clock.GetElapsedTime(started);
            RequireCuda(status, "complete the copy");
            RequireCuda(ServiceLookup.Get<ICudaDriver>().CopyDeviceToHost(Host, _device), "read the device frame back");
            return new StreamCopyTiming(mapTook, busyAfterMap, polls, doneAfter);
        }
    }

    /// <summary>
    /// One dedicated thread that runs the steps given to it in order, as the design's main thread keeps its import context
    /// current on itself; each step's failure is rethrown on the caller.
    /// </summary>
    private sealed class DedicatedThread : IDisposable
    {
        private readonly BlockingCollection<Action> _steps = [];
        private readonly Thread _thread;

        /// <summary>Initializes a new instance of the <see cref="DedicatedThread"/> class and starts its thread.</summary>
        /// <param name="name">The thread name.</param>
        internal DedicatedThread(string name)
        {
            _thread = new Thread(() =>
            {
                foreach (Action step in _steps.GetConsumingEnumerable())
                {
                    step();
                }
            })
            {
                IsBackground = true,
                Name = name,
            };
            _thread.Start();
        }

        /// <summary>Ends the thread after its last step.</summary>
        public void Dispose()
        {
            _steps.CompleteAdding();
            _thread.Join();
            _steps.Dispose();
        }

        /// <summary>Runs one step on the thread and waits for it.</summary>
        /// <typeparam name="T">The step's result type.</typeparam>
        /// <param name="step">The step.</param>
        /// <returns>The step's result.</returns>
        internal T Run<T>(Func<T> step)
        {
            T result = default!;
            Exception? failure = null;
            using var done = new ManualResetEventSlim();
            _steps.Add(() =>
            {
                try
                {
                    failure = Record.Exception(() => { result = step(); });
                }
                finally
                {
                    done.Set();
                }
            });
            done.Wait();
            if (failure is not null)
            {
                ExceptionDispatchInfo.Capture(failure).Throw();
            }

            return result;
        }
    }
}
