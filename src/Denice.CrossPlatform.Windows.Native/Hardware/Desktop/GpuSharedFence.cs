// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;
using Vortice.Direct3D11;

namespace Denice.CrossPlatform.Windows.Native.Hardware.Desktop;

/// <summary>
/// The owned <see cref="IGpuSharedFence"/> adapter over <c>ID3D11Fence</c> references. It holds no state; each reference
/// is the caller's <see cref="GpuSharedFenceState"/> (a <see cref="SharedFence"/> handle). It is made only in this assembly's <see cref="Registration.Register"/>
/// and handed out only as its interface.
/// </summary>
internal sealed class GpuSharedFence : IGpuSharedFence
{
    /// <summary>Initializes a new instance of the <see cref="GpuSharedFence"/> class.</summary>
    internal GpuSharedFence()
    {
    }

    /// <inheritdoc />
    public Handle CreateSharedHandle(Handle fence)
    {
        GpuSharedFenceState state = OwnHandles.State<GpuSharedFenceState>(fence);

        // Vortice's binding takes a non-null name; an empty name (L"") makes an unnamed NT object, as NULL would.
        return new FenceShare(state.Fence.CreateSharedHandle(null, string.Empty));
    }

    /// <inheritdoc />
    public void CloseSharedHandle(Handle handle) => ServiceLookup.Get<ISharedHandle>().Close(OwnHandles.Pointer<FenceShare>(handle));

    /// <inheritdoc />
    public void Signal(Handle fence, ulong value)
    {
        GpuSharedFenceState state = OwnHandles.State<GpuSharedFenceState>(fence);
        using var commands = state.Commands.QueryInterface<ID3D11DeviceContext4>();
        commands.Signal(state.Fence, value);
        commands.Flush();
    }

    /// <inheritdoc />
    public ulong CompletedValue(Handle fence)
    {
        GpuSharedFenceState state = OwnHandles.State<GpuSharedFenceState>(fence);
        return state.Fence.CompletedValue;
    }

    /// <inheritdoc />
    public void Release(Handle fence)
    {
        GpuSharedFenceState state = OwnHandles.State<GpuSharedFenceState>(fence);
        state.Fence.Dispose();
    }
}
