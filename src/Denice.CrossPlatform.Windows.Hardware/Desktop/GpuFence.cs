// Copyright (c) Denice.ai. All rights reserved.

using Vortice.Direct3D11;

namespace Denice.CrossPlatform.Windows.Hardware.Desktop;

/// <summary>
/// The owned <see cref="IGpuFence"/> adapter over <c>D3D11_QUERY_EVENT</c> queries on a device's immediate context. It holds
/// no state; each query is the caller's <see cref="GpuFenceState"/>. It is made only in this assembly's
/// <see cref="Registration.Register"/> and handed out only as its interface.
/// </summary>
internal sealed class GpuFence : IGpuFence
{
    /// <summary>Initializes a new instance of the <see cref="GpuFence"/> class.</summary>
    internal GpuFence()
    {
    }

    /// <inheritdoc />
    public void Signal(GpuFenceState fence)
    {
        ArgumentNullException.ThrowIfNull(fence);
        fence.Commands.End(fence.Query);
        fence.Commands.Flush();
    }

    /// <inheritdoc />
    public int Poll(GpuFenceState fence)
    {
        ArgumentNullException.ThrowIfNull(fence);
        return fence.Commands.GetData(fence.Query, 0, 0, AsyncGetDataFlags.DoNotFlush).Code;
    }

    /// <inheritdoc />
    public void Release(GpuFenceState fence)
    {
        ArgumentNullException.ThrowIfNull(fence);
        fence.Query.Dispose();
    }
}
