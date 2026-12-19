// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Windows.Native.Hardware.Desktop;

/// <summary>
/// An EGL display on ANGLE (<c>EGLDisplay</c>), as callers hold it: <see cref="IAngle.GetPlatformDisplay"/> makes it and
/// <see cref="IAngle.Terminate"/> ends it.
/// </summary>
/// <param name="Value">The <c>EGLDisplay</c>.</param>
internal sealed record AngleDisplay(nint Value) : Handle<nint>(Value);
