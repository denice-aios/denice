// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.CrossPlatform.MacOS.Native;

namespace Denice.CrossPlatform.Tests;

/// <summary>A Cocoa application with no AppKit behind it: it hands out scripted events and counts pools and dispatches.</summary>
internal sealed class FakeCocoaEventLoop : IAppKitApplication
{
    private readonly Queue<Handle> _events = new();

    /// <inheritdoc />
    public bool QuitRequested => false;

    internal int OpenPools { get; private set; }

    internal int Pumps { get; private set; }

    internal List<nint> Sent { get; } = [];

    /// <summary>Gets the number of timely activities begun and not yet ended.</summary>
    internal int TimelyActivities { get; private set; }

    internal int Starts { get; private set; }

    public void Start() => Starts++;

    public void AttachCefProtocol()
    {
        // No CEF application protocol without CEF.
    }

    /// <inheritdoc />
    public Handle CreatePool()
    {
        OpenPools++;
        return new AutoreleasePool(OpenPools);
    }

    /// <inheritdoc />
    public void ReleasePool(Handle pool) => OpenPools--;

    /// <inheritdoc />
    public Handle? NextEvent() => _events.Count > 0 ? _events.Dequeue() : null;

    /// <inheritdoc />
    public void SendEvent(Handle evt) => Sent.Add(((AppKitEvent)evt).Value);

    /// <inheritdoc />
    public void UpdateWindows() => Pumps++;

    /// <inheritdoc />
    public IDisposable BeginTimelyActivity(string reason)
    {
        TimelyActivities++;
        return new Ending(this);
    }

    /// <summary>Queues events for the next pump.</summary>
    /// <param name="events">The event identities.</param>
    internal void Queue(params nint[] events)
    {
        foreach (nint evt in events)
        {
            _events.Enqueue(new AppKitEvent(evt));
        }
    }

    private sealed class Ending(FakeCocoaEventLoop loop) : IDisposable
    {
        private bool _ended;

        public void Dispose()
        {
            if (!_ended)
            {
                _ended = true;
                loop.TimelyActivities--;
            }
        }
    }
}
