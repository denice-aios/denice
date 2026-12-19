// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Windows.Native.Hardware.Desktop;

/// <summary>
/// An EGL frame buffer configuration on ANGLE (<c>EGLConfig</c>), as callers hold it: <see cref="IAngle.ChooseConfig"/>
/// makes it.
/// </summary>
/// <param name="Value">The <c>EGLConfig</c>.</param>
internal sealed record AngleConfig(nint Value) : Handle<nint>(Value);
