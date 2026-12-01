// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>
/// Owns one retained Objective-C or Core Foundation reference and releases it on disposal or abandonment, through the
/// owner of its release call: <see cref="ObjectiveCRuntime"/> sends <c>release</c> (an AppKit or Core Animation object is
/// released on the main thread, as AppKit requires, even when the finalizer thread abandons it) and
/// <see cref="CoreFoundation"/> calls <c>CFRelease</c>. Only those two owners construct it, so the release kind always
/// matches how the reference was retained.
/// </summary>
internal sealed class RetainedObject : SafeHandle
{
    private readonly Release _release;

    private RetainedObject(nint value, Release release)
        : base(0, ownsHandle: true)
    {
        _release = release;
        SetHandle(value);
    }

    /// <summary>How the reference is released.</summary>
    internal enum Release
    {
        /// <summary>An Objective-C <c>release</c> on the releasing thread (Metal, AVFoundation, Foundation objects).</summary>
        ObjectiveC,

        /// <summary>An Objective-C <c>release</c> on the main thread (AppKit and Core Animation objects).</summary>
        ObjectiveCOnMainThread,

        /// <summary>A Core Foundation <c>CFRelease</c>.</summary>
        CoreFoundation,
    }

    /// <inheritdoc />
    public override bool IsInvalid => handle == 0;

    /// <summary>Takes ownership of a retained reference; used by the owners of its release call.</summary>
    /// <param name="value">The retained reference.</param>
    /// <param name="release">How the reference is released.</param>
    /// <returns>The owning handle.</returns>
    internal static RetainedObject Own(nint value, Release release) => new(value, release);

    /// <inheritdoc />
    protected override bool ReleaseHandle()
    {
        if (_release == Release.CoreFoundation)
        {
            CoreFoundation.ReleaseRetained(handle);
        }
        else
        {
            ObjectiveCRuntime.ReleaseRetained(handle, _release == Release.ObjectiveCOnMainThread);
        }

        return true;
    }
}
