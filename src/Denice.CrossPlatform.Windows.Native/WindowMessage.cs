// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>The sequential Win32 MSG layout.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct WindowMessage
{
    /// <summary>The native Window field.</summary>
    internal nint Window;

    /// <summary>The native Id field.</summary>
    internal uint Id;

    /// <summary>The native WParam field.</summary>
    internal nuint WParam;

    /// <summary>The native LParam field.</summary>
    internal nint LParam;

    /// <summary>The native Time field.</summary>
    internal uint Time;

    /// <summary>The native X field.</summary>
    internal int X;

    /// <summary>The native Y field.</summary>
    internal int Y;

    /// <summary>The native Private field.</summary>
    internal uint Private;
}
