// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>The LP64 Xlib Event layout used by Linux x64 and ARM64.</summary>
[StructLayout(LayoutKind.Explicit, Size = 192)]
internal struct X11Event
{
    /// <summary>The native Type field.</summary>
    [FieldOffset(0)]
    internal int Type;

    /// <summary>The native Window field.</summary>
    [FieldOffset(32)]
    internal nuint Window;

    /// <summary>The native MessageType field.</summary>
    [FieldOffset(40)]
    internal nuint MessageType;

    /// <summary>The native Format field.</summary>
    [FieldOffset(48)]
    internal int Format;

    /// <summary>The native Data field.</summary>
    [FieldOffset(56)]
    internal nint Data;

    /// <summary>The native Width field.</summary>
    [FieldOffset(56)]
    internal int Width;

    /// <summary>The native Height field.</summary>
    [FieldOffset(60)]
    internal int Height;

    /// <summary>The native X field.</summary>
    [FieldOffset(64)]
    internal int X;

    /// <summary>The native Y field.</summary>
    [FieldOffset(68)]
    internal int Y;

    /// <summary>The native State field.</summary>
    [FieldOffset(80)]
    internal uint State;

    /// <summary>The native Button field.</summary>
    [FieldOffset(84)]
    internal uint Button;
}
