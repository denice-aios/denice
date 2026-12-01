// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.CrossPlatform.Windows.Hardware.Desktop;
using Denice.CrossPlatform.Windows.Hardware.Recording;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// A Direct3D 11 device with no GPU: it hands out fake textures, fences and one video processor, and records what it was
/// asked to create, open and copy. A test scripts the browser's shared texture layout, the removed reason and each fence.
/// </summary>
internal sealed class FakeGpuDevice : IGpuDevice
{
    /// <summary>The fake native device pointer.</summary>
    internal const nint Pointer = 0xD3D0;

    /// <inheritdoc />
    public nint NativePointer => Pointer;

    /// <inheritdoc />
    public bool IsMultithreadProtected { get; private set; }

    /// <inheritdoc />
    public DisplayAdapter Adapter { get; set; } = new("Fake GPU", 0x10DE, 0x2204, false);

    /// <inheritdoc />
    public int RemovedReason { get; set; }

    /// <summary>Gets or sets the layout of each shared texture opened.</summary>
    internal GpuTextureLayout SharedLayout { get; set; } = new(64, 48, GpuFormat.Bgra8, 1, 1, 1);

    /// <summary>Gets or sets the fence the next <see cref="CreateFence"/> returns; a new one each time when unset.</summary>
    internal Func<FakeGpuFence> Fences { get; set; } = () => new FakeGpuFence();

    /// <summary>Gets the textures created, in order.</summary>
    internal List<FakeGpuTexture> Created { get; } = [];

    /// <summary>Gets how each created texture is bound, in order.</summary>
    internal List<GpuTextureUse> CreatedUses { get; } = [];

    /// <summary>Gets the shared textures opened, in order.</summary>
    internal List<FakeGpuTexture> Opened { get; } = [];

    /// <summary>Gets the NT handles opened, in order.</summary>
    internal List<nint> OpenedHandles { get; } = [];

    /// <summary>Gets the copies submitted.</summary>
    internal List<TextureCopy> Copies { get; } = [];

    /// <summary>Gets the fences created.</summary>
    internal List<FakeGpuFence> CreatedFences { get; } = [];

    /// <summary>Gets the video processor this device hands out.</summary>
    internal FakeVideoProcessor Processor { get; } = new();

    /// <summary>Gets a value indicating whether the device was released.</summary>
    internal bool IsDisposed { get; private set; }

    /// <inheritdoc />
    public void ProtectMultithreaded() => IsMultithreadProtected = true;

    /// <inheritdoc />
    public IGpuTexture CreateTexture(uint width, uint height, GpuFormat format, GpuTextureUse use)
    {
        var texture = FakeGpuTexture.Create(width, height, format);
        Created.Add(texture);
        CreatedUses.Add(use);
        return texture;
    }

    /// <inheritdoc />
    public IGpuTexture CreateTexture(uint width, uint height, GpuFormat format, GpuTextureUse use, nint pixels, uint rowPitch) =>
        CreateTexture(width, height, format, use);

    /// <inheritdoc />
    public IGpuTexture OpenSharedTexture(nint handle)
    {
        var texture = new FakeGpuTexture(SharedLayout);
        OpenedHandles.Add(handle);
        Opened.Add(texture);
        return texture;
    }

    /// <inheritdoc />
    public void Copy(IGpuTexture destination, IGpuTexture source) => Copies.Add(new TextureCopy(destination, source));

    /// <inheritdoc />
    public IGpuFence CreateFence()
    {
        FakeGpuFence fence = Fences();
        CreatedFences.Add(fence);
        return fence;
    }

    /// <inheritdoc />
    public IVideoProcessor CreateVideoProcessor() => Processor;

    /// <inheritdoc />
    public void Dispose() => IsDisposed = true;

    /// <summary>One submitted copy.</summary>
    /// <param name="Destination">The texture written.</param>
    /// <param name="Source">The texture read.</param>
    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct TextureCopy(IGpuTexture Destination, IGpuTexture Source);
}
