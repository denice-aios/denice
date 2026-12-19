// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.MacOS.Native.Hardware.Desktop;

/// <summary>A location in window points, origin at the bottom left as Cocoa reports it.</summary>
/// <param name="X">The horizontal position in points.</param>
/// <param name="Y">The vertical position in points, measured up from the bottom edge.</param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct WindowPoint(double X, double Y);
