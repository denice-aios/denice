// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Vortice.Direct3D11;

namespace Denice.CrossPlatform.Windows.Native.Hardware.Desktop;

/// <summary>
/// The owned <see cref="IGpuFence"/> adapter over <c>D3D11_QUERY_EVENT</c> queries on a device's immediate context. It holds
/// no state; each query is the caller's <see cref="GpuFenceState"/> (a <see cref="EventQuery"/> handle). It is made only in this assembly's
/// <see cref="Registration.Register"/> and handed out only as its interface.
/// </summary>
internal sealed class GpuFence : IGpuFence
{
    /// <summary>Initializes a new instance of the <see cref="GpuFence"/> class.</summary>
    internal GpuFence()
    {
    }

    /// <inheritdoc />
    public void Signal(Handle fence)
    {
        GpuFenceState state = OwnHandles.State<GpuFenceState>(fence);
        state.Commands.End(state.Query);
        state.Commands.Flush();
    }

    /// <inheritdoc />
    public int Poll(Handle fence)
    {
        GpuFenceState state = OwnHandles.State<GpuFenceState>(fence);
        return state.Commands.GetData(state.Query, 0, 0, AsyncGetDataFlags.DoNotFlush).Code;
    }

    /// <inheritdoc />
    public void Release(Handle fence)
    {
        GpuFenceState state = OwnHandles.State<GpuFenceState>(fence);
        state.Query.Dispose();
    }
}
