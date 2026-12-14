// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Windows.Native.Hardware.Desktop;

/// <summary>
/// A Direct3D 11 device's <c>ID3D11Device*</c> as callers hold it, borrowed for the device's lifetime:
/// <see cref="IGpuDevice.NativePointer"/> makes it and <see cref="IAngle.CreateDevice"/> binds ANGLE to it.
/// </summary>
/// <param name="Value">The <c>ID3D11Device*</c>.</param>
internal sealed record Direct3DDevicePointer(nint Value) : Handle<nint>(Value);
