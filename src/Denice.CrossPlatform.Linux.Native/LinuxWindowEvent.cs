// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>One window event as the desktop uses it (<see cref="IX11Window.NextEvent"/>). Pointer positions are in window pixels.</summary>
/// <param name="Kind">What happened.</param>
/// <param name="X">The pointer's x, for pointer and button kinds.</param>
/// <param name="Y">The pointer's y, for pointer and button kinds.</param>
/// <param name="Width">The new width, for <see cref="LinuxWindowEventKind.Resized"/>.</param>
/// <param name="Height">The new height, for <see cref="LinuxWindowEventKind.Resized"/>.</param>
/// <param name="Button">The X button number (1-3 buttons, 4-7 wheel), for the button kinds.</param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct LinuxWindowEvent(LinuxWindowEventKind Kind, int X, int Y, int Width, int Height, int Button);
