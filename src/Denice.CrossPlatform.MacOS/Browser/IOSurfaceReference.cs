// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.MacOS.Browser;

/// <summary>A callback-borrowed IOSurface from CEF. Consumers finish native reads before the paint callback returns and
/// never release the surface.</summary>
/// <param name="Surface">The nonzero borrowed IOSurface reference.</param>
[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
internal readonly record struct IOSurfaceReference(nint Surface)
{
    /// <summary>Gets the nonzero borrowed IOSurface reference.</summary>
    public nint Surface { get; } = Surface != 0 ? Surface : throw new ArgumentException("A shared texture is required.", nameof(Surface));
}
