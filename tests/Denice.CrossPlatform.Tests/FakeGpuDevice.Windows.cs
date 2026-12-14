// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.Abstractions.Contracts;
using Denice.CrossPlatform.Windows.Native.Hardware.Desktop;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// A Direct3D 11 device with no GPU: it hands out fake textures, fences and one video processor, and records what it was
/// asked to create, open and copy. A test scripts the browser's shared texture layout, the removed reason and each fence.
/// Its GPU (<see cref="FakeGraphicsAdapters"/>) makes it and answers the device service for its <see cref="State"/>.
/// </summary>
internal sealed class FakeGpuDevice
{
    /// <summary>The fake native device pointer.</summary>
    internal const nint Pointer = 0xD3D0;

    private readonly FakeGraphicsAdapters _gpu;

    /// <summary>Initializes a new instance of the <see cref="FakeGpuDevice"/> class.</summary>
    /// <param name="gpu">The GPU that made it, which makes its textures.</param>
    /// <param name="state">The state the device service hands out for it.</param>
    /// <param name="processor">The video processor it hands out.</param>
    internal FakeGpuDevice(FakeGraphicsAdapters gpu, Handle state, FakeVideoProcessor processor)
    {
        _gpu = gpu;
        State = state;
        Processor = processor;
    }

    /// <summary>Gets the state the device service hands out for this device.</summary>
    internal Handle State { get; }

    /// <summary>Gets a value indicating whether the immediate context was made multithread protected.</summary>
    internal bool IsMultithreadProtected { get; private set; }

    /// <summary>Gets or sets the adapter the device reports.</summary>
    internal DisplayAdapter Adapter { get; set; } = new("Fake GPU", 0x10DE, 0x2204, false, 0x1_0000_A001);

    /// <summary>Gets or sets the removed reason the device reports.</summary>
    internal int RemovedReason { get; set; }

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

    /// <summary>Gets the shared fences created, in order.</summary>
    internal List<FakeGpuSharedFence> CreatedSharedFences { get; } = [];

    /// <summary>Gets the shared fences opened, in order.</summary>
    internal List<FakeGpuSharedFence> OpenedSharedFences { get; } = [];

    /// <summary>Gets the video processor this device hands out.</summary>
    internal FakeVideoProcessor Processor { get; }

    /// <summary>Gets a value indicating whether the device was released.</summary>
    internal bool IsDisposed { get; private set; }

    /// <summary>Makes the immediate context multithread protected.</summary>
    internal void ProtectMultithreaded() => IsMultithreadProtected = true;

    /// <summary>Creates a single-level, single-sample texture.</summary>
    /// <param name="width">The pixel width.</param>
    /// <param name="height">The pixel height.</param>
    /// <param name="format">The pixel format.</param>
    /// <param name="use">How it is bound.</param>
    /// <returns>The texture.</returns>
    internal FakeGpuTexture CreateTexture(uint width, uint height, GpuFormat format, GpuTextureUse use)
    {
        FakeGpuTexture texture = _gpu.NewTexture(width, height, format);
        Created.Add(texture);
        CreatedUses.Add(use);
        return texture;
    }

    /// <summary>Opens a shared texture, with the scripted <see cref="SharedLayout"/>.</summary>
    /// <param name="handle">The NT handle.</param>
    /// <returns>The texture.</returns>
    internal FakeGpuTexture OpenSharedTexture(nint handle)
    {
        FakeGpuTexture texture = _gpu.NewTexture(SharedLayout);
        OpenedHandles.Add(handle);
        Opened.Add(texture);
        return texture;
    }

    /// <summary>Records a copy.</summary>
    /// <param name="destination">The texture written.</param>
    /// <param name="source">The texture read.</param>
    internal void Copy(FakeGpuTexture destination, FakeGpuTexture source) => Copies.Add(new TextureCopy(destination, source));

    /// <summary>Creates the next scripted fence.</summary>
    /// <returns>The fence.</returns>
    internal FakeGpuFence CreateFence()
    {
        FakeGpuFence fence = _gpu.Track(Fences());
        CreatedFences.Add(fence);
        return fence;
    }

    /// <summary>Creates a shared fence at zero.</summary>
    /// <returns>The fence.</returns>
    internal FakeGpuSharedFence CreateSharedFence()
    {
        FakeGpuSharedFence fence = _gpu.Track(new FakeGpuSharedFence());
        CreatedSharedFences.Add(fence);
        return fence;
    }

    /// <summary>Opens a reference to a shared fence another device created.</summary>
    /// <param name="created">The fence the handle was made from.</param>
    /// <returns>The reference.</returns>
    internal FakeGpuSharedFence OpenSharedFence(FakeGpuSharedFence created)
    {
        FakeGpuSharedFence fence = _gpu.Track(new FakeGpuSharedFence(created));
        OpenedSharedFences.Add(fence);
        return fence;
    }

    /// <summary>Releases the device.</summary>
    internal void Release() => IsDisposed = true;

    /// <summary>One submitted copy.</summary>
    /// <param name="Destination">The texture written.</param>
    /// <param name="Source">The texture read.</param>
    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct TextureCopy(FakeGpuTexture Destination, FakeGpuTexture Source);
}
