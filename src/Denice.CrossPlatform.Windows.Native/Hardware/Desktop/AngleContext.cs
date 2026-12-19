// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Windows.Native.Hardware.Desktop;

/// <summary>
/// An EGL rendering context on ANGLE (<c>EGLContext</c>), as callers hold it: <see cref="IAngle.CreateContext"/> makes it
/// and <see cref="IAngle.DestroyContext"/> destroys it.
/// </summary>
/// <param name="Value">The <c>EGLContext</c>.</param>
internal sealed record AngleContext(nint Value) : Handle<nint>(Value);
