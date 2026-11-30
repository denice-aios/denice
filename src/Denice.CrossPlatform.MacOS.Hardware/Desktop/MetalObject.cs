// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.MacOS.Hardware.Desktop;

/// <summary>
/// Owns one retained Objective-C reference of the GPU window and releases it on disposal or abandonment. An AppKit or
/// Core Animation object must be released on the main thread: when the release runs anywhere else (the finalizer thread,
/// after an abandoned window) it is handed to the main thread with <c>performSelectorOnMainThread:</c>, so the thread
/// affinity is kept by the owner of the reference rather than assumed of its callers. Metal objects are thread-safe and
/// release where they are.
/// </summary>
internal sealed class MetalObject : SafeHandle
{
    private readonly bool _mainThreadOnly;

    private MetalObject(nint value, bool mainThreadOnly)
        : base(0, ownsHandle: true)
    {
        _mainThreadOnly = mainThreadOnly;
        SetHandle(value);
    }

    /// <inheritdoc />
    public override bool IsInvalid => handle == 0;

    /// <summary>Takes ownership of a retained Metal object, which may be released on any thread.</summary>
    /// <param name="value">The retained reference.</param>
    /// <returns>The owning handle.</returns>
    internal static MetalObject Metal(nint value) => new(value, mainThreadOnly: false);

    /// <summary>Takes ownership of a retained AppKit or Core Animation object, which is released on the main thread.</summary>
    /// <param name="value">The retained reference.</param>
    /// <returns>The owning handle.</returns>
    internal static MetalObject MainThread(nint value) => new(value, mainThreadOnly: true);

    /// <inheritdoc />
    protected override bool ReleaseHandle()
    {
        nint release = MetalNative.Selector("release");
        if (!_mainThreadOnly || MetalNative.GetBool(MetalNative.GetClass("NSThread"), MetalNative.Selector("isMainThread")) != 0)
        {
            _ = MetalNative.Send(handle, release);
        }
        else
        {
            _ = MetalNative.Send(handle, MetalNative.Selector("performSelectorOnMainThread:withObject:waitUntilDone:"), release, 0, 0);
        }

        return true;
    }
}
