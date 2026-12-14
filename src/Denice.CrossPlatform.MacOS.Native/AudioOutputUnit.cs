// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>
/// A started output audio unit and the render target its callback reaches. Disposing it stops, uninitializes and disposes
/// the unit through <see cref="AudioToolbox"/> and only then releases the target, so no callback runs after disposal
/// returns. Only <see cref="AudioToolbox"/> constructs it.
/// </summary>
internal sealed class AudioOutputUnit : SafeHandle
{
    private GCHandle _target;

    private AudioOutputUnit(nint unit, GCHandle target)
        : base(0, ownsHandle: true)
    {
        _target = target;
        SetHandle(unit);
    }

    /// <inheritdoc />
    public override bool IsInvalid => handle == 0;

    /// <summary>Takes ownership of a started unit and its render target's handle.</summary>
    /// <param name="unit">The started unit.</param>
    /// <param name="target">The render target's handle, the unit's render callback context.</param>
    /// <returns>The owning handle.</returns>
    internal static AudioOutputUnit Own(nint unit, GCHandle target) => new(unit, target);

    /// <inheritdoc />
    protected override bool ReleaseHandle()
    {
        AudioToolbox.ReleaseOutputUnit(handle);
        _target.Free();
        return true;
    }
}
