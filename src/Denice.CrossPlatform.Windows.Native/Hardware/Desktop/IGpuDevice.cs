// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.CrossPlatform.Windows.Native.Hardware.Recording;
using Xilium.CefGlue;

namespace Denice.CrossPlatform.Windows.Native.Hardware.Desktop;

/// <summary>
/// The hardware Direct3D 11 device shared by ANGLE, the Skia compositor, the browser texture import and the encoder, with
/// its immediate context. Each member is one native step; the compositor, the browser frame import, the converter and the
/// recorder own every decision (sizes, formats, layouts, deadlines, error wording), so that logic runs against a fake on
/// any machine. It is the behaviour half of a device: the device itself is a <see cref="Direct3DDevice"/> handle its owner holds.
/// </summary>
public interface IGpuDevice
{
    /// <summary>Gets the native <c>ID3D11Device</c> pointer, borrowed for the device's lifetime (ANGLE binds to it).</summary>
    /// <param name="device">The device.</param>
    /// <returns>The pointer, a <see cref="Direct3DDevicePointer"/> handle.</returns>
    Handle NativePointer(Handle device);

    /// <summary>Gets a value indicating whether the immediate context is multithread protected.</summary>
    /// <param name="device">The device.</param>
    /// <returns>Whether it is protected.</returns>
    bool IsMultithreadProtected(Handle device);

    /// <summary>Gets the adapter the device runs on.</summary>
    /// <param name="device">The device.</param>
    /// <returns>The adapter.</returns>
    DisplayAdapter Adapter(Handle device);

    /// <summary>Gets the device's removed reason HRESULT (<c>S_OK</c> while the device is live).</summary>
    /// <param name="device">The device.</param>
    /// <returns>The HRESULT.</returns>
    int RemovedReason(Handle device);

    /// <summary>Makes the immediate context multithread protected, so Media Foundation may use the device too.</summary>
    /// <param name="device">The device.</param>
    void ProtectMultithreaded(Handle device);

    /// <summary>Creates a single-level, single-sample texture in default GPU memory.</summary>
    /// <param name="device">The device.</param>
    /// <param name="width">The pixel width.</param>
    /// <param name="height">The pixel height.</param>
    /// <param name="format">The pixel format; never <see cref="GpuFormat.Other"/>.</param>
    /// <param name="use">How the texture is bound.</param>
    /// <returns>The texture, owned by the caller.</returns>
    Handle CreateTexture(Handle device, uint width, uint height, GpuFormat format, GpuTextureUse use);

    /// <summary>Submits a copy of one texture's contents into another of the same layout on the immediate context.</summary>
    /// <param name="device">The device.</param>
    /// <param name="destination">The texture written.</param>
    /// <param name="source">The texture read.</param>
    void Copy(Handle device, Handle destination, Handle source);

    /// <summary>Creates an event query on the immediate context.</summary>
    /// <param name="device">The device.</param>
    /// <returns>The fence, owned by the caller.</returns>
    Handle CreateFence(Handle device);

    /// <summary>
    /// Creates a shared fence (<c>ID3D11Device5::CreateFence</c> with <c>D3D11_FENCE_FLAG_SHARED</c>) whose completed value
    /// starts at zero; <see cref="IGpuSharedFence.Signal"/> on this device's immediate context raises it.
    /// </summary>
    /// <param name="device">The device.</param>
    /// <returns>The fence, owned by the caller.</returns>
    Handle CreateSharedFence(Handle device);

    /// <summary>Opens a borrowed NT shared fence handle (<c>ID3D11Device5::OpenSharedFence</c>); the handle itself stays its owner's.</summary>
    /// <param name="device">The device.</param>
    /// <param name="handle">The NT handle <see cref="IGpuSharedFence.CreateSharedHandle"/> made, a <see cref="FenceShare"/>.</param>
    /// <returns>A reference to the shared fence on this device, owned by the caller.</returns>
    Handle OpenSharedFence(Handle device, Handle handle);

    /// <summary>
    /// Reads the Direct3D 11 NT shared texture handle CEF lent one accelerated paint callback, for
    /// <see cref="OpenSharedTexture"/> during that callback only; the handle stays CEF's and is never closed.
    /// </summary>
    /// <param name="info">CEF's borrowed paint information.</param>
    /// <returns>The borrowed texture handle, a <see cref="BorrowedTexture"/>.</returns>
    /// <exception cref="ArgumentException">CEF supplied no texture.</exception>
    Handle BorrowFrame(CefAcceleratedPaintInfo info);

    /// <summary>Opens a shared texture handle (<c>OpenSharedResource1</c>); the handle itself stays its owner's.</summary>
    /// <param name="device">The device.</param>
    /// <param name="handle">The NT handle: a <see cref="TextureShare"/> <see cref="IGpuTexture.CreateSharedHandle"/> made,
    /// or a <see cref="BorrowedTexture"/> <see cref="BorrowFrame"/> made.</param>
    /// <returns>A reference to the shared texture on this device, owned by the caller.</returns>
    /// <exception cref="ArgumentException"><paramref name="handle"/> is neither.</exception>
    Handle OpenSharedTexture(Handle device, Handle handle);

    /// <summary>Opens the device's hardware video processing (the RGB to NV12 converter).</summary>
    /// <param name="device">The device.</param>
    /// <returns>The video processor, owned by the caller.</returns>
    Handle CreateVideoProcessor(Handle device);

    /// <summary>Releases the device reference and its immediate context.</summary>
    /// <param name="device">The device.</param>
    void Release(Handle device);

    /// <summary>Creates a single-level, single-sample texture in default GPU memory with initial pixels.</summary>
    /// <param name="device">The device.</param>
    /// <param name="width">The pixel width.</param>
    /// <param name="height">The pixel height.</param>
    /// <param name="format">The pixel format; never <see cref="GpuFormat.Other"/>.</param>
    /// <param name="use">How the texture is bound.</param>
    /// <param name="pixels">The first row of the initial pixels, read during the call.</param>
    /// <param name="rowPitch">The bytes between initial pixel rows.</param>
    /// <returns>The texture, owned by the caller.</returns>
    internal Handle CreateTexture(Handle device, uint width, uint height, GpuFormat format, GpuTextureUse use, nint pixels, uint rowPitch);
}
