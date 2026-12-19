// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>One decoded window message (<see cref="IWin32Window.NextEvent"/>). Points are client-area physical pixels.</summary>
/// <param name="Kind">What happened.</param>
/// <param name="X">The pointer's client x, for pointer and wheel events.</param>
/// <param name="Y">The pointer's client y, for pointer and wheel events.</param>
/// <param name="Button">The button that went down or up; <see cref="PointerButton.None"/> otherwise.</param>
/// <param name="ButtonsHeld">Whether the left, right or middle button is still held after this event.</param>
/// <param name="WheelX">The horizontal wheel delta (<c>WM_MOUSEHWHEEL</c>), 120 per notch.</param>
/// <param name="WheelY">The vertical wheel delta (<c>WM_MOUSEWHEEL</c>), 120 per notch.</param>
/// <param name="Failure">What failed, for <see cref="WindowEventKind.Failed"/>; otherwise <see langword="null"/>.</param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct WindowEvent(WindowEventKind Kind, int X, int Y, PointerButton Button, bool ButtonsHeld, int WheelX, int WheelY, string? Failure);
