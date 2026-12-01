// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.MacOS.Native;

namespace Denice.CrossPlatform.Tests;

/// <summary>A Cocoa application with no AppKit behind it: it hands out scripted events and counts pools and dispatches.</summary>
internal sealed class FakeCocoaEventLoop : IAppKitApplication
{
    private readonly Queue<nint> _events = new();

    /// <inheritdoc />
    public bool QuitRequested => false;

    internal int OpenPools { get; private set; }

    internal int Pumps { get; private set; }

    internal List<nint> Sent { get; } = [];

    /// <inheritdoc />
    public nint CreatePool()
    {
        OpenPools++;
        return OpenPools;
    }

    /// <inheritdoc />
    public void ReleasePool(nint pool) => OpenPools--;

    /// <inheritdoc />
    public nint NextEvent() => _events.Count > 0 ? _events.Dequeue() : 0;

    /// <inheritdoc />
    public void SendEvent(nint evt) => Sent.Add(evt);

    /// <inheritdoc />
    public void UpdateWindows() => Pumps++;

    /// <summary>Queues events for the next pump.</summary>
    /// <param name="events">The event identities.</param>
    internal void Queue(params nint[] events)
    {
        foreach (nint evt in events)
        {
            _events.Enqueue(evt);
        }
    }
}
