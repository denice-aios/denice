// Copyright (c) Denice.ai. All rights reserved.

using Vortice.Direct3D11;

namespace Denice.CrossPlatform.Windows.Hardware.Desktop;

/// <summary>
/// The owned <see cref="IGpuSharedFence"/> adapter over <c>ID3D11Fence</c> references. It holds no state; each reference
/// is the caller's <see cref="GpuSharedFenceState"/>. It is made only in this assembly's <see cref="Registration.Register"/>
/// and handed out only as its interface.
/// </summary>
internal sealed class GpuSharedFence : IGpuSharedFence
{
    /// <summary>Initializes a new instance of the <see cref="GpuSharedFence"/> class.</summary>
    internal GpuSharedFence()
    {
    }

    /// <inheritdoc />
    public nint CreateSharedHandle(GpuSharedFenceState fence)
    {
        ArgumentNullException.ThrowIfNull(fence);

        // Vortice's binding takes a non-null name; an empty name (L"") makes an unnamed NT object, as NULL would.
        return fence.Fence.CreateSharedHandle(null, string.Empty);
    }

    /// <inheritdoc />
    public void CloseSharedHandle(nint handle) => SharedHandle.Close(handle);

    /// <inheritdoc />
    public void Signal(GpuSharedFenceState fence, ulong value)
    {
        ArgumentNullException.ThrowIfNull(fence);
        using var commands = fence.Commands.QueryInterface<ID3D11DeviceContext4>();
        commands.Signal(fence.Fence, value);
        commands.Flush();
    }

    /// <inheritdoc />
    public ulong CompletedValue(GpuSharedFenceState fence)
    {
        ArgumentNullException.ThrowIfNull(fence);
        return fence.Fence.CompletedValue;
    }

    /// <inheritdoc />
    public void Release(GpuSharedFenceState fence)
    {
        ArgumentNullException.ThrowIfNull(fence);
        fence.Fence.Dispose();
    }
}
