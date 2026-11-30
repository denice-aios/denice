// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.MacOS.Desktop;

/// <summary>
/// The Cocoa application's event loop as the desktop drives it on the main thread: autorelease pools, the next pending
/// event, dispatch and window updates. The desktop's frame loop reaches AppKit only through this, so its pacing, timeouts
/// and error handling run against a fake off the main thread.
/// </summary>
internal interface ICocoaEventLoop
{
    /// <summary>Pushes a new autorelease pool.</summary>
    /// <returns>The pool.</returns>
    nint CreatePool();

    /// <summary>Drains and releases an autorelease pool.</summary>
    /// <param name="pool">The pool from <see cref="CreatePool"/>.</param>
    void ReleasePool(nint pool);

    /// <summary>Takes the next pending event without waiting; running the main run loop also drains the main dispatch queue.</summary>
    /// <returns>The event, or zero when none is pending.</returns>
    nint NextEvent();

    /// <summary>Dispatches an event through the application.</summary>
    /// <param name="evt">The event.</param>
    void SendEvent(nint evt);

    /// <summary>Lets the application update its windows after a batch of events.</summary>
    void UpdateWindows();
}
