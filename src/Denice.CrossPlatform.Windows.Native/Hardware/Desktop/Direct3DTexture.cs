// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Windows.Native.Hardware.Desktop;

/// <summary>
/// An owned reference to a Direct3D 11 texture as callers hold it: its <see cref="GpuTextureState"/>, which only this
/// assembly reads. <see cref="IGpuDevice"/> makes it and <see cref="IGpuTexture"/> releases it.
/// </summary>
/// <param name="Value">The texture's state.</param>
internal sealed record Direct3DTexture(GpuTextureState Value) : Handle<GpuTextureState>(Value);
