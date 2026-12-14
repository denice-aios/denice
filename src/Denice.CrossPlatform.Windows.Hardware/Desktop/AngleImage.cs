// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Windows.Native.Hardware.Desktop;

/// <summary>
/// An EGL image on ANGLE over a Direct3D 11 texture (<c>EGLImage</c>), as callers hold it:
/// <see cref="IAngle.CreateTextureImage"/> makes it and <see cref="IAngle.DestroyImage"/> destroys it.
/// </summary>
/// <param name="Value">The <c>EGLImage</c>.</param>
internal sealed record AngleImage(nint Value) : Handle<nint>(Value);
