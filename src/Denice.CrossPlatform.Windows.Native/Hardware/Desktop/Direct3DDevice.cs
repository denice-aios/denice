// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Windows.Native.Hardware.Desktop;

/// <summary>
/// A hardware Direct3D 11 device as callers hold it: its <see cref="GpuDeviceState"/>, which only this assembly reads.
/// <see cref="IGraphicsAdapters"/> makes it and <see cref="IGpuDevice"/> takes it back.
/// </summary>
/// <param name="Value">The device's state.</param>
internal sealed record Direct3DDevice(GpuDeviceState Value) : Handle<GpuDeviceState>(Value);
