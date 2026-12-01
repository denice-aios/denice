// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>The sequential Win32 POINT layout.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct WindowPoint
{
    /// <summary>The native X field.</summary>
    internal int X;

    /// <summary>The native Y field.</summary>
    internal int Y;
}
