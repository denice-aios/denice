// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Linux.Native.Hardware.Desktop;

/// <summary>
/// A GLES fence as <see cref="IEglGraphics.FenceSync"/> hands it out: the <c>GLsync</c>, which its holder passes back to <see cref="IEglGraphics"/> without reading.
/// </summary>
/// <param name="Value">The <c>GLsync</c>.</param>
internal sealed record GlSync(nint Value) : Handle<nint>(Value);
