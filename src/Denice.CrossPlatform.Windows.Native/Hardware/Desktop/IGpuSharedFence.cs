// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Windows.Native.Hardware.Desktop;

/// <summary>
/// The steps on one reference to a shared Direct3D 11 fence (<c>ID3D11Fence</c>): one device signals a rising value after
/// its submitted work, and any device that opened the fence reads the value the GPU has reached without waiting. Its owner
/// decides which values mean what and how long to keep reading. It is the behaviour half of a shared fence: the reference is
/// a <see cref="SharedFence"/> handle its owner holds, made by <see cref="IGpuDevice.CreateSharedFence"/> or
/// <see cref="IGpuDevice.OpenSharedFence"/>.
/// </summary>
public interface IGpuSharedFence
{
    /// <summary>Creates an NT handle another device opens the fence through (<c>ID3D11Fence::CreateSharedHandle</c>).</summary>
    /// <param name="fence">The fence.</param>
    /// <returns>The handle, a <see cref="FenceShare"/> owned by the caller and closed by <see cref="CloseSharedHandle"/>.</returns>
    Handle CreateSharedHandle(Handle fence);

    /// <summary>Closes a handle <see cref="CreateSharedHandle"/> made; references already opened through it stay valid.</summary>
    /// <param name="handle">The handle.</param>
    void CloseSharedHandle(Handle handle);

    /// <summary>
    /// Sets the fence to a value once all work submitted so far on the reference's device completes
    /// (<c>ID3D11DeviceContext4::Signal</c>), and flushes the commands to the GPU.
    /// </summary>
    /// <param name="fence">The fence, on the device whose work it follows.</param>
    /// <param name="value">The value, above every value signalled before.</param>
    void Signal(Handle fence, ulong value);

    /// <summary>Reads the value the GPU has reached (<c>ID3D11Fence::GetCompletedValue</c>) without waiting or flushing.</summary>
    /// <param name="fence">The fence, on any device that created or opened it.</param>
    /// <returns>The completed value; <see cref="ulong.MaxValue"/> once the device was removed.</returns>
    ulong CompletedValue(Handle fence);

    /// <summary>Releases the reference.</summary>
    /// <param name="fence">The fence.</param>
    void Release(Handle fence);
}
