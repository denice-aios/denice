// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.Windows.Native.Hardware.Recording;

/// <summary>A decoded video stream's frame size.</summary>
/// <param name="Width">The frame width.</param>
/// <param name="Height">The frame height.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct DecodedVideoFormat(uint Width, uint Height);
