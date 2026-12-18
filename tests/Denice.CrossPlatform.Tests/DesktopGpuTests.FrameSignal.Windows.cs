// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using System.Runtime.InteropServices;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.Windows.Desktop;
using Denice.CrossPlatform.Windows.Native.Hardware;
using Denice.CrossPlatform.Windows.Native.Hardware.Desktop;
using Denice.TestHelpers;
using SkiaSharp;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The Windows proof of the frame-ownership design's Decision 2B on the GPU: the main thread's own Direct3D 11 device (the
/// import device) on the adapter of the compositor's device (the draw device, ANGLE's) makes pictures the draw device
/// opens through NT handles, and a shared fence the draw device signals with each frame number is read on the import
/// device without waiting. The adapter, the fence values and the timings go to the test output as the run's evidence.
/// </summary>
public sealed partial class DesktopGpuTests
{
    // Frames signalled on the shared fence; two seconds of a 60 Hz window.
    private const ulong SignalledFrames = 120;

    // The longest any single GPU step here may take before the run fails (the browser copy's default deadline).
    private static readonly TimeSpan GpuStepLimit = TimeSpan.FromSeconds(10);

    [Fact]
    [Trait("Category", "GpuHardware")]
    public void ImportDevicePicturesOpenOnTheDrawDeviceAndTheSharedFenceReachesEveryFrame()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        IGpuDevice devices = ServiceLookup.Get<IGpuDevice>();
        var context = WindowsGpuContext.Create();
        using (context)
        {
            Handle draw = context.Device;
            DisplayAdapter adapter = devices.Adapter(draw);
            _output.WriteLine(DescribeAdapter("Draw device (the compositor's, ANGLE's)", adapter));
            Handle import = WindowsGpuContext.CreateDeviceOnAdapterOf(draw);
            try
            {
                DisplayAdapter importAdapter = devices.Adapter(import);
                _output.WriteLine(DescribeAdapter("Import device", importAdapter));
                Assert.Equal(adapter.Luid, importAdapter.Luid);
                ProveSharedPictureAndFence(context, import);
                Assert.Equal(0, devices.RemovedReason(draw));
                Assert.Equal(0, devices.RemovedReason(import));
                _output.WriteLine("Neither device was removed.");
            }
            finally
            {
                devices.Release(import);
            }
        }

        Assert.False(context.CleanupFailed);
    }

    [Fact]
    [Trait("Category", "GpuHardware")]
    public void TheSharedHandleOwnerClosesAFencesNtHandle_SoItNoLongerOpens()
    {
        // The NT handle a shared fence is opened through opens while it is open; once the shared-handle owner
        // (ISharedHandle, which every CloseSharedHandle goes through) closes it, opening it fails.
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        IGpuDevice devices = ServiceLookup.Get<IGpuDevice>();
        IGpuSharedFence fences = ServiceLookup.Get<IGpuSharedFence>();
        var context = WindowsGpuContext.Create();
        using (context)
        {
            Handle draw = context.Device;
            Handle fence = devices.CreateSharedFence(draw);
            try
            {
                Handle handle = fences.CreateSharedHandle(fence);
                fences.Release(devices.OpenSharedFence(draw, handle));

                ServiceLookup.Get<ISharedHandle>().Close(OwnHandles.Pointer<FenceShare>(handle));

                Assert.ThrowsAny<Exception>(() => devices.OpenSharedFence(draw, handle));
            }
            finally
            {
                fences.Release(fence);
            }
        }

        Assert.False(context.CleanupFailed);
    }

    private static string DescribeAdapter(string role, DisplayAdapter adapter) =>
        string.Create(CultureInfo.InvariantCulture, $"{role}: {adapter.Description}; vendor=0x{adapter.VendorId:X4}; device=0x{adapter.DeviceId:X4}; luid=0x{adapter.Luid:X16}; software={adapter.IsSoftware}.");

    private void ProveSharedPictureAndFence(WindowsGpuContext context, Handle import)
    {
        IGpuDevice devices = ServiceLookup.Get<IGpuDevice>();
        IGpuTexture textures = ServiceLookup.Get<IGpuTexture>();
        Handle picture = CreateSharedPicture(import);
        try
        {
            Handle handle = textures.CreateSharedHandle(picture);
            Handle opened;
            try
            {
                opened = devices.OpenSharedTexture(context.Device, handle);
            }
            finally
            {
                textures.CloseSharedHandle(handle);
            }

            try
            {
                using (SKSurface target = context.CreatePresentationTarget(64, 64))
                {
                    context.DrawTexture(opened, target.Canvas, new SKRect(0, 0, 8, 8), new SKRect(0, 0, 64, 64));
                    AssertCornerColors(target, 64, 64);
                }

                _output.WriteLine("The import device's shareable picture, opened once on the draw device through its NT handle, drew red/green/blue/yellow corners through ANGLE.");
                SignalFramesThroughSharedFence(context.Device, import, opened);
            }
            finally
            {
                textures.Release(opened);
            }
        }
        finally
        {
            textures.Release(picture);
        }
    }

    private Handle CreateSharedPicture(Handle import)
    {
        IGpuDevice devices = ServiceLookup.Get<IGpuDevice>();
        IGpuTexture textures = ServiceLookup.Get<IGpuTexture>();
        IGpuFence queries = ServiceLookup.Get<IGpuFence>();
        TimeProvider clock = ServiceLookup.Get<TimeProvider>();
        using SKBitmap pattern = CornerPattern(SKColorType.Rgba8888);
        Handle source = devices.CreateTexture(import, 8, 8, GpuFormat.Rgba8, GpuTextureUse.ShaderResource, pattern.GetPixels(), (uint)pattern.RowBytes);
        Handle copied = devices.CreateFence(import);
        Handle picture = devices.CreateTexture(import, 8, 8, GpuFormat.Rgba8, GpuTextureUse.ShaderResource | GpuTextureUse.RenderTarget | GpuTextureUse.Shared);
        try
        {
            // The import side waits for its own copy with an event query on its own device, as the main thread will.
            devices.Copy(import, picture, source);
            queries.Signal(copied);
            long submitted = clock.GetTimestamp();
            int status = 1;
            PollUntil(
                () =>
                {
                    status = queries.Poll(copied);
                    return status != 1;
                },
                clock,
                GpuStepLimit,
                () => "The import device's picture copy was still pending after 10 s.");
            Assert.Equal(0, status);
            _output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Import copy into the shareable picture completed {clock.GetElapsedTime(submitted).TotalMicroseconds:0} us after submission."));
            return picture;
        }
        catch
        {
            textures.Release(picture);
            throw;
        }
        finally
        {
            queries.Release(copied);
            textures.Release(source);
        }
    }

    private void SignalFramesThroughSharedFence(Handle draw, Handle import, Handle opened)
    {
        IGpuDevice devices = ServiceLookup.Get<IGpuDevice>();
        IGpuSharedFence fences = ServiceLookup.Get<IGpuSharedFence>();
        Handle signalled = devices.CreateSharedFence(draw);
        try
        {
            Handle observed;
            Handle handle = fences.CreateSharedHandle(signalled);
            try
            {
                observed = devices.OpenSharedFence(import, handle);
            }
            finally
            {
                fences.CloseSharedHandle(handle);
            }

            try
            {
                Assert.Equal(0UL, fences.CompletedValue(signalled));
                Assert.Equal(0UL, fences.CompletedValue(observed));
                SignalEachFrame(new FencePair(draw, import, signalled, observed), opened);
                Assert.Equal(SignalledFrames, fences.CompletedValue(signalled));
                Assert.Equal(SignalledFrames, fences.CompletedValue(observed));
                _output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Shared fence: created on the draw device, opened on the import device; signalled 1..{SignalledFrames} after a copy each; final values draw={fences.CompletedValue(signalled)} import={fences.CompletedValue(observed)}."));
            }
            finally
            {
                fences.Release(observed);
            }
        }
        finally
        {
            fences.Release(signalled);
        }
    }

    private void SignalEachFrame(FencePair fence, Handle opened)
    {
        IGpuDevice devices = ServiceLookup.Get<IGpuDevice>();
        IGpuSharedFence fences = ServiceLookup.Get<IGpuSharedFence>();
        TimeProvider clock = ServiceLookup.Get<TimeProvider>();
        Handle work = devices.CreateTexture(fence.Draw, 8, 8, GpuFormat.Rgba8, GpuTextureUse.ShaderResource);
        try
        {
            var latencies = new List<double>((int)SignalledFrames);
            int pendingAtFirstRead = 0;
            for (ulong frame = 1; frame <= SignalledFrames; frame++)
            {
                // Real work on the draw device's immediate context, then the frame number after it.
                devices.Copy(fence.Draw, work, opened);
                fences.Signal(fence.Signalled, frame);
                long signalledAt = clock.GetTimestamp();
                ulong reached = fences.CompletedValue(fence.Observed);
                pendingAtFirstRead += reached < frame ? 1 : 0;
                PollUntil(
                    () =>
                    {
                        reached = fences.CompletedValue(fence.Observed);
                        return reached >= frame;
                    },
                    clock,
                    GpuStepLimit,
                    () => string.Create(CultureInfo.InvariantCulture, $"The import device's fence read {fences.CompletedValue(fence.Observed)} 10 s after frame {frame} was signalled; the draw device's read {fences.CompletedValue(fence.Signalled)}; removed reasons draw=0x{devices.RemovedReason(fence.Draw):X8} import=0x{devices.RemovedReason(fence.Import):X8}."));

                // A removed device reads UINT64_MAX; only the exact frame number proves the signal arrived.
                Assert.Equal(frame, reached);
                latencies.Add(clock.GetElapsedTime(signalledAt).TotalMicroseconds);
            }

            latencies.Sort();
            _output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Import-side reads: {pendingAtFirstRead} of {SignalledFrames} frames still pending at the first read after the signal; signal-to-observed us min={latencies[0]:0} median={latencies[latencies.Count / 2]:0} max={latencies[^1]:0}."));
        }
        finally
        {
            ServiceLookup.Get<IGpuTexture>().Release(work);
        }
    }

    /// <summary>The shared fence's two references and the devices they are on.</summary>
    /// <param name="Draw">The draw device, which signals.</param>
    /// <param name="Import">The import device, which reads.</param>
    /// <param name="Signalled">The fence the draw device created.</param>
    /// <param name="Observed">The fence the import device opened through its handle.</param>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct FencePair(Handle Draw, Handle Import, Handle Signalled, Handle Observed);
}
