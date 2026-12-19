// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>A render stream buffer's state (<see cref="IRenderOutput.TryMeasure"/>).</summary>
/// <param name="Free">The frames that can be written now.</param>
/// <param name="Queued">The frames the device will play before them.</param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct RenderSpace(int Free, int Queued);
