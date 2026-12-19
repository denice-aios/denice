// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.MacOS.Native;

namespace Denice.CrossPlatform.MacOS.Native.Hardware.Desktop;

/// <summary>
/// A GPU signal, as plain state: a Metal shared event on the window's device. The draw queue sets its value once the work
/// committed before it completes, and any thread reads the value without waiting, so no completion handler (an
/// Objective-C block carrying state) is needed. <see cref="IMetalWindow.CreateSignal"/> creates it and
/// <see cref="IMetalWindow.ReleaseSignal"/> releases it.
/// </summary>
internal sealed class MetalSignalState
{
    /// <summary>Initializes a new instance of the <see cref="MetalSignalState"/> class.</summary>
    /// <param name="sharedEvent">The retained <c>MTLSharedEvent</c>.</param>
    internal MetalSignalState(RetainedObject sharedEvent) => Event = sharedEvent;

    /// <summary>Gets the retained <c>MTLSharedEvent</c>.</summary>
    internal RetainedObject Event { get; }
}
