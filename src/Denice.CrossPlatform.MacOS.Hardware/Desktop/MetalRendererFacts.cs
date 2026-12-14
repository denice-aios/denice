// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.MacOS.Native.Hardware.Desktop;

/// <summary>The Metal device facts Chromium's Metal renderer (ANGLE) checks before it agrees to run on this Mac.</summary>
/// <param name="GpuName">The system default Metal device's name, or <see langword="null"/> when there is no Metal device.</param>
/// <param name="HasMetalDevice">Whether <c>MTLCreateSystemDefaultDevice</c> returned a device.</param>
/// <param name="SupportsMac2Family">Whether that device reports <c>supportsFamily:MTLGPUFamilyMac2</c>.</param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct MetalRendererFacts(string? GpuName, bool HasMetalDevice, bool SupportsMac2Family);
