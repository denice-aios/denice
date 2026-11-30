// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>The sequential Win32 RECT layout.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct WindowRectangle
{
    /// <summary>The native Left field.</summary>
    internal int Left;

    /// <summary>The native Top field.</summary>
    internal int Top;

    /// <summary>The native Right field.</summary>
    internal int Right;

    /// <summary>The native Bottom field.</summary>
    internal int Bottom;
}
