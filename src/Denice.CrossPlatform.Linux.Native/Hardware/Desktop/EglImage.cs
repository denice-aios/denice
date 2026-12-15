// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Linux.Native.Hardware.Desktop;

/// <summary>
/// A DMA-BUF image as <see cref="IEglGraphics.CreateDmaBufImage"/> hands it out: the <c>EGLImage</c>, which its holder passes back to <see cref="IEglGraphics"/> without reading.
/// </summary>
/// <param name="Value">The <c>EGLImage</c>.</param>
internal sealed record EglImage(nint Value) : Handle<nint>(Value);
