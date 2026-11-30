// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.MacOS.Desktop;

/// <summary>
/// The owned <see cref="ICocoaEventLoop"/> adapter over the DENICE Cocoa application. It is <c>internal</c> with a
/// <c>private</c> constructor and handed out only as its interface.
/// </summary>
internal sealed class CocoaEventLoop : ICocoaEventLoop
{
    private readonly nint _application;

    // Private constructor (Wall 1): only this class's own factory constructs it.
    private CocoaEventLoop(nint application) => _application = application;

    /// <inheritdoc />
    public nint CreatePool() => MacNative.Call(MacNative.Class("NSAutoreleasePool"), "new");

    /// <inheritdoc />
    public void ReleasePool(nint pool) => MacNative.Release(pool);

    /// <inheritdoc />
    public nint NextEvent() => MacApplication.NextEvent(_application);

    /// <inheritdoc />
    public void SendEvent(nint evt) => MacNative.Call(_application, "sendEvent:", evt);

    /// <inheritdoc />
    public void UpdateWindows() => MacNative.Call(_application, "updateWindows");

    /// <summary>Registers and starts the DENICE Cocoa application; once per process, on the main thread.</summary>
    /// <returns>The event loop, as its interface.</returns>
    internal static ICocoaEventLoop Create() => new CocoaEventLoop(MacApplication.Create());
}
