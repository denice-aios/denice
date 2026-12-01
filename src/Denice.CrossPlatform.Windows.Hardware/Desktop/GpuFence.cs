// Copyright (c) Denice.ai. All rights reserved.

using Vortice.Direct3D11;

namespace Denice.CrossPlatform.Windows.Hardware.Desktop;

/// <summary>
/// The owned <see cref="IGpuFence"/> adapter over one <c>D3D11_QUERY_EVENT</c> on the device's immediate context. It is
/// <c>internal</c> with a <c>private</c> constructor and handed out only as its interface.
/// </summary>
internal sealed class GpuFence : IGpuFence
{
    private readonly ID3D11DeviceContext _commands;
    private readonly ID3D11Query _query;

    // Private constructor (Wall 1): only this class's own factory constructs it.
    private GpuFence(ID3D11DeviceContext commands, ID3D11Query query)
    {
        _commands = commands;
        _query = query;
    }

    /// <inheritdoc />
    public void Signal()
    {
        _commands.End(_query);
        _commands.Flush();
    }

    /// <inheritdoc />
    public int Poll() => _commands.GetData(_query, 0, 0, AsyncGetDataFlags.DoNotFlush).Code;

    /// <inheritdoc />
    public void Dispose() => _query.Dispose();

    /// <summary>Creates an event query on a device, signalled through its immediate context.</summary>
    /// <param name="device">The device.</param>
    /// <param name="commands">The device's immediate context, borrowed for the fence's lifetime.</param>
    /// <returns>The fence, as its interface.</returns>
    internal static IGpuFence Create(ID3D11Device device, ID3D11DeviceContext commands) =>
        new GpuFence(commands, device.CreateQuery(new QueryDescription(QueryType.Event)));
}
