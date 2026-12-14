// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>
/// A desktop window as <see cref="IWin32Window.Open"/> hands it out; this assembly's ANGLE owner reads its HWND back for
/// <c>eglCreateWindowSurface</c>.
/// </summary>
/// <param name="Value">The window's state.</param>
internal sealed record Win32WindowReference(Win32WindowState Value) : Handle<Win32WindowState>(Value);
