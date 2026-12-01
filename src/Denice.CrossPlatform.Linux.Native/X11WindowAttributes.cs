// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>The LP64 Xlib WindowAttributes layout used by Linux x64 and ARM64.</summary>
[StructLayout(LayoutKind.Explicit, Size = 112)]
internal struct X11WindowAttributes
{
    /// <summary>The native EventMask field.</summary>
    [FieldOffset(72)]
    internal nint EventMask;

    /// <summary>The native Colormap field.</summary>
    [FieldOffset(96)]
    internal nuint Colormap;
}
