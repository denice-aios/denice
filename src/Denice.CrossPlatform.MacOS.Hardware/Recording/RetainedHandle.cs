// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.MacOS.Hardware.Recording;

/// <summary>
/// Owns one retained Objective-C or Core Foundation reference held by the video writer and releases it on disposal or
/// abandonment. (The audio track in Denice.CrossPlatform.MacOS keeps its own handle type over its own imports, so audio
/// never depends on this hardware assembly.)
/// </summary>
internal sealed class RetainedHandle : SafeHandle
{
    private readonly bool _coreFoundation;

    private RetainedHandle(nint value, bool coreFoundation)
        : base(0, ownsHandle: true)
    {
        _coreFoundation = coreFoundation;
        SetHandle(value);
    }

    /// <inheritdoc />
    public override bool IsInvalid => handle == 0;

    /// <summary>Takes ownership of a retained native reference.</summary>
    /// <param name="value">The retained native reference.</param>
    /// <param name="coreFoundation">Whether the reference uses Core Foundation release.</param>
    /// <returns>The owning safe handle.</returns>
    internal static RetainedHandle Own(nint value, bool coreFoundation = false) => new(value, coreFoundation);

    /// <inheritdoc />
    protected override bool ReleaseHandle()
    {
        if (_coreFoundation)
        {
            VideoNative.CFRelease(handle);
        }
        else
        {
            _ = VideoNative.Send(handle, "release");
        }

        return true;
    }
}
