// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Linux.Native.Hardware.Desktop;

/// <summary>
/// The window's GLES context as <see cref="IEglGraphics.NativeContext"/> hands it out: the <c>EGLContext</c>, which no other assembly reads.
/// </summary>
/// <param name="Value">The <c>EGLContext</c>.</param>
internal sealed record EglContext(nint Value) : Handle<nint>(Value);
