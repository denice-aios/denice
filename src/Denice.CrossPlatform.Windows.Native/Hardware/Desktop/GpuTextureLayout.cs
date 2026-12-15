// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.Windows.Native.Hardware.Desktop;

/// <summary>A two-dimensional texture's layout as its description reports it.</summary>
/// <param name="Width">The pixel width.</param>
/// <param name="Height">The pixel height.</param>
/// <param name="Format">The pixel format.</param>
/// <param name="ArraySize">The number of array slices.</param>
/// <param name="MipLevels">The number of mip levels.</param>
/// <param name="SampleCount">The multisample count.</param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct GpuTextureLayout(uint Width, uint Height, GpuFormat Format, uint ArraySize, uint MipLevels, uint SampleCount);
