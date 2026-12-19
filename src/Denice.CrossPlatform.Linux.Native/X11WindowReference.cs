// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>
/// A desktop window as <see cref="IX11Window.CreateWindow"/> hands it out; this assembly's EGL owner reads its X window id
/// back for <c>eglCreateWindowSurface</c>.
/// </summary>
/// <param name="Value">The window's state.</param>
internal sealed record X11WindowReference(X11WindowState Value) : Handle<X11WindowState>(Value);
