// Copyright (c) Denice.ai. All rights reserved.

using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices.Marshalling;
using Denice.CrossPlatform.Windows.Browser;

namespace Denice.CrossPlatform.Tests;

/// <summary>A managed device enumerator whose default render endpoint is created on demand.</summary>
[GeneratedComClass]
[SuppressMessage("Security", "S6640", Justification = "Test fake of a COM interface with unmanaged out pointers.")]
internal sealed unsafe partial class FakeEnumerator : IMMDeviceEnumerator
{
    private readonly Dictionary<string, FakeEndpoint> _devices = new(StringComparer.Ordinal);
    private int _defaultCalls;
    private nint _registered;

    /// <summary>Gets or sets the default endpoint's factory; null means no default endpoint (E_NOTFOUND).</summary>
    internal Func<int, FakeEndpoint>? Default { get; set; }

    /// <summary>Gets or sets the status EnumAudioEndpoints returns.</summary>
    internal int EnumStatus { get; set; } = ComNative.NotImplemented;

    /// <summary>Gets the GetDefaultAudioEndpoint calls.</summary>
    internal int DefaultCalls => Volatile.Read(ref _defaultCalls);

    /// <summary>Gets the notification client registered and not yet unregistered.</summary>
    internal nint Registered => Volatile.Read(ref _registered);

    /// <summary>Gets the times a notification client was unregistered.</summary>
    internal int Unregistered { get; private set; }

    /// <inheritdoc />
    public int EnumAudioEndpoints(int flow, uint stateMask, nint* devices)
    {
        *devices = 0;
        return EnumStatus;
    }

    /// <inheritdoc />
    public int GetDefaultAudioEndpoint(int flow, int role, nint* endpoint)
    {
        _ = Interlocked.Increment(ref _defaultCalls);
        if (Default is not { } create)
        {
            *endpoint = 0;
            return ComNative.NotFound;
        }

        *endpoint = ComNative.Expose(create(flow), typeof(IMMDevice).GUID);
        return ComNative.Ok;
    }

    /// <inheritdoc />
    public int GetDevice(nint id, nint* device)
    {
        if (_devices.TryGetValue(new string((char*)id), out FakeEndpoint? found))
        {
            *device = ComNative.Expose(found, typeof(IMMDevice).GUID);
            return ComNative.Ok;
        }

        *device = 0;
        return ComNative.NotFound;
    }

    /// <inheritdoc />
    public int RegisterEndpointNotificationCallback(nint client)
    {
        Volatile.Write(ref _registered, client);
        return ComNative.Ok;
    }

    /// <inheritdoc />
    public int UnregisterEndpointNotificationCallback(nint client)
    {
        if (Volatile.Read(ref _registered) == client)
        {
            Volatile.Write(ref _registered, 0);
            Unregistered++;
        }

        return ComNative.Ok;
    }

    /// <summary>Adds an endpoint GetDevice finds by id.</summary>
    /// <param name="id">Its id.</param>
    /// <param name="device">The endpoint.</param>
    internal void Add(string id, FakeEndpoint device) => _devices[id] = device;
}
