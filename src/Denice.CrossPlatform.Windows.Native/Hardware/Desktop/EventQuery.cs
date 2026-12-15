// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Windows.Native.Hardware.Desktop;

/// <summary>
/// A Direct3D 11 event query as callers hold it: its <see cref="GpuFenceState"/>, which only this assembly reads.
/// <see cref="IGpuDevice.CreateFence"/> makes it and <see cref="IGpuFence"/> takes it back.
/// </summary>
/// <param name="Value">The query's state.</param>
internal sealed record EventQuery(GpuFenceState Value) : Handle<GpuFenceState>(Value);
