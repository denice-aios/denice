// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Windows.Native.Hardware.Desktop;

/// <summary>
/// An EGL device ANGLE made over a Direct3D 11 device (<c>EGLDeviceEXT</c>), as callers hold it:
/// <see cref="IAngle.CreateDevice"/> makes it and <see cref="IAngle.ReleaseDevice"/> releases it.
/// </summary>
/// <param name="Value">The <c>EGLDeviceEXT</c>.</param>
internal sealed record AngleDevice(nint Value) : Handle<nint>(Value);
