// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Windows.Hardware.Desktop;

namespace Denice.CrossPlatform.Tests;

/// <summary>A scripted list of DXGI adapters: device creation succeeds with a fake device unless an index has a failure HRESULT.</summary>
internal sealed class FakeGraphicsAdapters : IGraphicsAdapters
{
    private readonly DisplayAdapter[] _adapters;

    /// <summary>Initializes a new instance of the <see cref="FakeGraphicsAdapters"/> class.</summary>
    /// <param name="adapters">The adapters, in DXGI order.</param>
    internal FakeGraphicsAdapters(params DisplayAdapter[] adapters)
    {
        _adapters = adapters;
    }

    /// <summary>Gets the HRESULT device creation fails with, per adapter index.</summary>
    internal Dictionary<uint, int> Failures { get; } = [];

    /// <summary>Gets the adapter indexes a device was asked of, in order.</summary>
    internal List<uint> CreateAttempts { get; } = [];

    /// <summary>Gets the devices created.</summary>
    internal List<FakeGpuDevice> Created { get; } = [];

    /// <summary>Gets a value indicating whether the adapters were released.</summary>
    internal bool IsDisposed { get; private set; }

    /// <inheritdoc />
    public bool TryDescribe(uint index, out DisplayAdapter adapter)
    {
        bool exists = index < _adapters.Length;
        adapter = exists ? _adapters[index] : default;
        return exists;
    }

    /// <inheritdoc />
    public int CreateDevice(uint index, out IGpuDevice? device)
    {
        CreateAttempts.Add(index);
        if (Failures.TryGetValue(index, out int failure))
        {
            device = null;
            return failure;
        }

        var created = new FakeGpuDevice();
        Created.Add(created);
        device = created;
        return 0;
    }

    /// <inheritdoc />
    public void Dispose() => IsDisposed = true;
}
