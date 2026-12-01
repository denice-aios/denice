// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Windows.Hardware.Recording;

namespace Denice.CrossPlatform.Windows.Hardware.Desktop;

/// <summary>
/// The hardware Direct3D 11 device shared by ANGLE, the Skia compositor, the browser texture import and the encoder, with
/// its immediate context. Each member is one native step; the compositor, the browser frame import, the converter and the
/// recorder that hold it own every decision (sizes, formats, layouts, deadlines, error wording), so that logic runs against
/// a fake on any machine.
/// </summary>
internal interface IGpuDevice : IDisposable
{
    /// <summary>Gets the native <c>ID3D11Device</c> pointer, borrowed for the device's lifetime (ANGLE binds to it).</summary>
    nint NativePointer { get; }

    /// <summary>Gets a value indicating whether the immediate context is multithread protected.</summary>
    bool IsMultithreadProtected { get; }

    /// <summary>Gets the adapter the device runs on.</summary>
    DisplayAdapter Adapter { get; }

    /// <summary>Gets the device's removed reason HRESULT (<c>S_OK</c> while the device is live).</summary>
    int RemovedReason { get; }

    /// <summary>Makes the immediate context multithread protected, so Media Foundation may use the device too.</summary>
    void ProtectMultithreaded();

    /// <summary>Creates a single-level, single-sample texture in default GPU memory.</summary>
    /// <param name="width">The pixel width.</param>
    /// <param name="height">The pixel height.</param>
    /// <param name="format">The pixel format; never <see cref="GpuFormat.Other"/>.</param>
    /// <param name="use">How the texture is bound.</param>
    /// <returns>The texture, owned by the caller.</returns>
    IGpuTexture CreateTexture(uint width, uint height, GpuFormat format, GpuTextureUse use);

    /// <summary>Creates a single-level, single-sample texture in default GPU memory with initial pixels.</summary>
    /// <param name="width">The pixel width.</param>
    /// <param name="height">The pixel height.</param>
    /// <param name="format">The pixel format; never <see cref="GpuFormat.Other"/>.</param>
    /// <param name="use">How the texture is bound.</param>
    /// <param name="pixels">The first row of the initial pixels, read during the call.</param>
    /// <param name="rowPitch">The bytes between initial pixel rows.</param>
    /// <returns>The texture, owned by the caller.</returns>
    IGpuTexture CreateTexture(uint width, uint height, GpuFormat format, GpuTextureUse use, nint pixels, uint rowPitch);

    /// <summary>Opens a borrowed NT shared texture handle (<c>OpenSharedResource1</c>); the handle itself stays its owner's.</summary>
    /// <param name="handle">The NT handle.</param>
    /// <returns>A reference to the shared texture, owned by the caller.</returns>
    IGpuTexture OpenSharedTexture(nint handle);

    /// <summary>Submits a copy of one texture's contents into another of the same layout on the immediate context.</summary>
    /// <param name="destination">The texture written.</param>
    /// <param name="source">The texture read.</param>
    void Copy(IGpuTexture destination, IGpuTexture source);

    /// <summary>Creates an event query on the immediate context.</summary>
    /// <returns>The fence, owned by the caller.</returns>
    IGpuFence CreateFence();

    /// <summary>Opens the device's hardware video processing (the RGB to NV12 converter).</summary>
    /// <returns>The video processor, owned by the caller.</returns>
    IVideoProcessor CreateVideoProcessor();
}
