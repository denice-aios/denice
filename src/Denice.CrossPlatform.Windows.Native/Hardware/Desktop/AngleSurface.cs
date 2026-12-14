// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Windows.Native.Hardware.Desktop;

/// <summary>
/// An EGL surface on ANGLE (<c>EGLSurface</c>): a pbuffer, a window surface or a texture surface, as callers hold it. The
/// <see cref="IAngle"/> calls that create one make it and <see cref="IAngle.DestroySurface"/> destroys it.
/// </summary>
/// <param name="Value">The <c>EGLSurface</c>.</param>
internal sealed record AngleSurface(nint Value) : Handle<nint>(Value);
