// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Composition;
using Denice.CrossPlatform.Windows.Hardware.Desktop;
using Denice.Desktop.Browser;
using Denice.Desktop.Frames;

namespace Denice.CrossPlatform.Windows.Desktop;

/// <summary>
/// One browser layer's <see cref="LayerPictures.Count"/> pictures, and the main thread's copy of each borrowed CEF NT handle
/// into one of them on the import device (frame-ownership design, Decision 2B). It decides whether the browser's texture
/// layout is usable, when a picture is made again (a new size or format), and how long a pending copy may keep CEF's
/// texture; each picture is made shareable on the import device and opened once on the draw device through its NT handle.
/// Every Direct3D call goes through <see cref="IGpuDevice"/>, <see cref="IGpuTexture"/> and <see cref="IGpuFence"/>, fetched
/// from the lookup where it is used, so this logic runs against fakes on any machine. The deadline is measured on the
/// lookup's clock. Only the main thread makes, copies into and frees the pictures; the core hands a picture to the main
/// thread only while the frames thread does not draw it.
/// </summary>
internal sealed class WindowsSharedFrame : IDisposable
{
    private readonly GpuDeviceState _import;
    private readonly GpuDeviceState _draw;
    private readonly GpuFenceState _completion;
    private readonly TimeSpan _copyTimeout;
    private readonly WindowsPicture?[] _pictures = new WindowsPicture?[LayerPictures.Count];

    /// <summary>Initializes a new instance of the <see cref="WindowsSharedFrame"/> class on the import and draw devices.</summary>
    /// <param name="import">The main thread's import device, borrowed; it outlives this layer.</param>
    /// <param name="draw">The compositor's draw device, borrowed; it outlives this layer.</param>
    /// <param name="copyTimeout">How long one copy may stay pending (browser.gpuCopyTimeoutSeconds).</param>
    internal WindowsSharedFrame(GpuDeviceState import, GpuDeviceState draw, TimeSpan copyTimeout)
    {
        ArgumentNullException.ThrowIfNull(import);
        ArgumentNullException.ThrowIfNull(draw);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(copyTimeout, TimeSpan.Zero);
        _copyTimeout = copyTimeout;
        _import = import;
        _draw = draw;
        _completion = ServiceLookup.Get<IGpuDevice>().CreateFence(import);
    }

    /// <summary>What one completion query result means for the borrowed source texture (approved GPU completion policy).</summary>
    internal enum CompletionStep
    {
        /// <summary>The copy finished; the borrowed texture can be returned to CEF.</summary>
        Done,

        /// <summary>The copy is still pending on a live device within the deadline.</summary>
        Wait,

        /// <summary>The device was removed or reset; the frame is invalid and the error is ordinary.</summary>
        DeviceLost,

        /// <summary>Still pending past the deadline on a live device: the process must end at once.</summary>
        DeadlinePassed,

        /// <summary>The query failed on a live device for no explained reason: the process must end at once.</summary>
        QueryFailed,
    }

    /// <inheritdoc />
    public void Dispose()
    {
        for (int picture = 0; picture < _pictures.Length; picture++)
        {
            if (_pictures[picture] is { } released)
            {
                Release(released);
                _pictures[picture] = null;
            }
        }

        ServiceLookup.Get<IGpuFence>().Release(_completion);
    }

    /// <summary>Classifies one completion query result (approved GPU completion policy).</summary>
    /// <param name="queryStatus">The HRESULT from ID3D11DeviceContext::GetData (S_OK done, S_FALSE pending).</param>
    /// <param name="removedReason">The device's GetDeviceRemovedReason HRESULT (S_OK while the device is live).</param>
    /// <param name="elapsed">Time since the copy was submitted.</param>
    /// <param name="deadline">The browser.gpuCopyTimeoutSeconds deadline.</param>
    /// <returns>What to do next.</returns>
    internal static CompletionStep Classify(int queryStatus, int removedReason, TimeSpan elapsed, TimeSpan deadline)
    {
        if (queryStatus == 0)
        {
            return CompletionStep.Done;
        }

        // DXGI_ERROR_DEVICE_REMOVED and _RESET from the query, or a removed-device reason: REMOVED, HUNG, RESET,
        // DRIVER_INTERNAL_ERROR or INVALID_CALL.
        if (queryStatus is unchecked((int)0x887A0005) or unchecked((int)0x887A0007)
            || removedReason is unchecked((int)0x887A0005) or unchecked((int)0x887A0007)
                or unchecked((int)0x887A0006) or unchecked((int)0x887A0020) or unchecked((int)0x887A0001))
        {
            return CompletionStep.DeviceLost;
        }

        if (queryStatus == 1)
        {
            return elapsed > deadline ? CompletionStep.DeadlinePassed : CompletionStep.Wait;
        }

        return CompletionStep.QueryFailed;
    }

    /// <summary>Gets one of the layer's pictures, or <see langword="null"/> before a frame was copied into it.</summary>
    /// <param name="picture">The picture, 0 to <see cref="LayerPictures.Count"/> - 1.</param>
    /// <returns>The picture.</returns>
    internal WindowsPicture? Picture(int picture) => _pictures[picture];

    /// <summary>
    /// Copies a callback-scoped browser texture into one of the layer's pictures on the import device, and waits for that
    /// copy only: CEF may reuse its texture once this returns.
    /// </summary>
    /// <param name="picture">The picture written, 0 to <see cref="LayerPictures.Count"/> - 1, which the core gave the main thread.</param>
    /// <param name="buffer">The borrowed CEF NT shared texture descriptor.</param>
    /// <param name="width">The reported coded width.</param>
    /// <param name="height">The reported coded height.</param>
    internal void Copy(int picture, scoped in BrowserGpuBuffer buffer, int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(picture);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(picture, _pictures.Length);
        if (buffer.IsNativePixmap || buffer.SharedTexture == 0 || width <= 0 || height <= 0)
        {
            throw new ArgumentException("CEF supplied an invalid shared texture or dimensions.", nameof(buffer));
        }

        // The opened reference is ours; the original HANDLE remains CEF-owned and is not closed.
        IGpuDevice device = ServiceLookup.Get<IGpuDevice>();
        IGpuTexture textures = ServiceLookup.Get<IGpuTexture>();
        GpuTextureState source = device.OpenSharedTexture(_import, buffer.SharedTexture);
        try
        {
            GpuTextureLayout layout = textures.Layout(source);
            if (layout.Width != (uint)width || layout.Height != (uint)height
                || layout.ArraySize != 1 || layout.MipLevels != 1 || layout.SampleCount != 1
                || layout.Format is not (GpuFormat.Bgra8 or GpuFormat.Rgba8))
            {
                throw new BrowserFrameException("CEF supplied an unsupported D3D11 browser texture layout.");
            }

            WindowsPicture target = EnsurePicture(picture, layout);
            device.Copy(_import, target.Import, source);
            WaitForCopy(device);
        }
        finally
        {
            textures.Release(source);
        }
    }

    private static void Release(WindowsPicture picture)
    {
        IGpuTexture textures = ServiceLookup.Get<IGpuTexture>();
        textures.Release(picture.Drawn);
        textures.Release(picture.Import);
    }

    private void WaitForCopy(IGpuDevice device)
    {
        IGpuFence fence = ServiceLookup.Get<IGpuFence>();
        TimeProvider clock = ServiceLookup.Get<TimeProvider>();
        fence.Signal(_completion);
        long submitted = clock.GetTimestamp();
        SpinWait spin = default;
        while (true)
        {
            int status = fence.Poll(_completion);
            int removed = status == 0 ? 0 : device.RemovedReason(_import);
            switch (Classify(status, removed, clock.GetElapsedTime(submitted), _copyTimeout))
            {
                case CompletionStep.Done:
                    return;
                case CompletionStep.DeviceLost:
                    throw new IOException("The D3D11 device was removed or reset; the browser GPU frame is invalid.");
                case CompletionStep.DeadlinePassed:
                    // A live device still owns a read of CEF's texture: returning it, or unwinding, could let CEF reuse
                    // memory the GPU is reading. The process ends instead.
                    BrowserGpuCopyTermination.Terminate(string.Create(CultureInfo.InvariantCulture, $"The browser GPU frame copy was still pending after {_copyTimeout.TotalSeconds:0.###} s (browser.gpuCopyTimeoutSeconds) on a live D3D11 device."));
                    break;
                case CompletionStep.QueryFailed:
                    BrowserGpuCopyTermination.Terminate(string.Create(CultureInfo.InvariantCulture, $"The browser GPU frame copy's completion query failed with 0x{status:X8} on a live D3D11 device."));
                    break;
                default:
                    spin.SpinOnce();
                    break;
            }
        }
    }

    /// <summary>
    /// Returns the layer's picture at the frame's size and format, making it again when either changed: a new shareable
    /// texture on the import device, opened once on the draw device through its NT handle, which is closed at once.
    /// </summary>
    private WindowsPicture EnsurePicture(int picture, GpuTextureLayout source)
    {
        if (_pictures[picture] is { } current && current.Width == source.Width && current.Height == source.Height && current.Format == source.Format)
        {
            return current;
        }

        IGpuDevice devices = ServiceLookup.Get<IGpuDevice>();
        IGpuTexture textures = ServiceLookup.Get<IGpuTexture>();
        GpuTextureState import = devices.CreateTexture(_import, source.Width, source.Height, source.Format, GpuTextureUse.ShaderResource | GpuTextureUse.RenderTarget | GpuTextureUse.Shared);
        GpuTextureState drawn;
        try
        {
            nint handle = textures.CreateSharedHandle(import);
            try
            {
                drawn = devices.OpenSharedTexture(_draw, handle);
            }
            finally
            {
                textures.CloseSharedHandle(handle);
            }
        }
        catch
        {
            textures.Release(import);
            throw;
        }

        var made = new WindowsPicture(import, drawn, source.Width, source.Height, source.Format);
        if (_pictures[picture] is { } replaced)
        {
            Release(replaced);
        }

        _pictures[picture] = made;
        return made;
    }
}
