// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>The LP64 Xlib VisualInfo layout used by Linux x64 and ARM64.</summary>
[StructLayout(LayoutKind.Explicit, Size = 64)]
internal struct X11VisualInfo
{
    /// <summary>The native Visual field.</summary>
    [FieldOffset(0)]
    internal nint Visual;

    /// <summary>The native Id field.</summary>
    [FieldOffset(8)]
    internal nuint Id;

    /// <summary>The native Screen field.</summary>
    [FieldOffset(16)]
    internal int Screen;

    /// <summary>The native Depth field.</summary>
    [FieldOffset(20)]
    internal int Depth;

    /// <summary>The native Class field.</summary>
    [FieldOffset(24)]
    internal int Class;

    /// <summary>The native RedMask field.</summary>
    [FieldOffset(32)]
    internal nuint RedMask;

    /// <summary>The native GreenMask field.</summary>
    [FieldOffset(40)]
    internal nuint GreenMask;

    /// <summary>The native BlueMask field.</summary>
    [FieldOffset(48)]
    internal nuint BlueMask;

    /// <summary>The native ColormapSize field.</summary>
    [FieldOffset(56)]
    internal int ColormapSize;

    /// <summary>The native BitsPerRgb field.</summary>
    [FieldOffset(60)]
    internal int BitsPerRgb;
}
