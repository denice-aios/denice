// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.Windows.Native.Hardware.Recording;

/// <summary>A pixel rectangle by its edges, as the video processor takes it.</summary>
/// <param name="Left">The left edge.</param>
/// <param name="Top">The top edge.</param>
/// <param name="Right">The right edge, exclusive.</param>
/// <param name="Bottom">The bottom edge, exclusive.</param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct VideoRect(int Left, int Top, int Right, int Bottom);
