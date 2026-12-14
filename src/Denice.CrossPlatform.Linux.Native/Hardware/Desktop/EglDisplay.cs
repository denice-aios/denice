// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Linux.Native.Hardware.Desktop;

/// <summary>
/// The EGL display as <see cref="IEglGraphics.Display"/> hands it out: the <c>EGLDisplay</c>, which its holder only tests for presence.
/// </summary>
/// <param name="Value">The <c>EGLDisplay</c>.</param>
internal sealed record EglDisplay(nint Value) : Handle<nint>(Value);
