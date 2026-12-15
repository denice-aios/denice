// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.MacOS.Native.Hardware.Desktop;

/// <summary>A window content view's size in points and the window's backing scale factor (pixels per point).</summary>
/// <param name="Width">The content width in points.</param>
/// <param name="Height">The content height in points.</param>
/// <param name="BackingScale">The pixels per point.</param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct WindowGeometry(double Width, double Height, double BackingScale);
