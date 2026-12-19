// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.Windows.Native.Hardware.Desktop;

/// <summary>One DXGI adapter as the system describes it.</summary>
/// <param name="Description">The adapter name.</param>
/// <param name="VendorId">The PCI vendor identifier.</param>
/// <param name="DeviceId">The PCI device identifier.</param>
/// <param name="IsSoftware">Whether DXGI flags the adapter as a software rasterizer.</param>
/// <param name="Luid">The adapter's locally unique identifier, which names this adapter (not a model) until the system restarts.</param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct DisplayAdapter(string Description, uint VendorId, uint DeviceId, bool IsSoftware, long Luid);
