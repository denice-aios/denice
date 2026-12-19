// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>
/// An Xlib display connection as <see cref="IX11Window.OpenDisplay"/> hands it out; this assembly's EGL owner reads it back
/// for <c>eglGetDisplay</c>.
/// </summary>
/// <param name="Value">The <c>Display*</c>.</param>
internal sealed record X11Connection(nint Value) : Handle<nint>(Value);
