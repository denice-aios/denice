// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.Linux.Native.Hardware.Recording;

/// <summary>What cuGLGetDevices reported for the current GL context.</summary>
/// <param name="Status">The CUDA status; zero is success.</param>
/// <param name="Count">The number of CUDA devices behind the GL context.</param>
/// <param name="Device">The first such device.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct CudaGlDevices(int Status, uint Count, int Device);
