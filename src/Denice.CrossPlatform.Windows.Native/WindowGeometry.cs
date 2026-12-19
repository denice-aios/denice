// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>A window's client area in physical pixels and the effective DPI of its monitor (<see cref="IWin32Window.Geometry"/>).</summary>
/// <param name="Width">The client width in pixels.</param>
/// <param name="Height">The client height in pixels.</param>
/// <param name="Dpi">The monitor's effective DPI (96 is 100% scale), or 0 when it cannot be read.</param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct WindowGeometry(int Width, int Height, int Dpi);
