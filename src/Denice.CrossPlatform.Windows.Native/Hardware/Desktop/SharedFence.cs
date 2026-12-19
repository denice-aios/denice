// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Windows.Native.Hardware.Desktop;

/// <summary>
/// A reference to a shared Direct3D 11 fence as callers hold it: its <see cref="GpuSharedFenceState"/>, which only this
/// assembly reads. <see cref="IGpuDevice"/> makes it and <see cref="IGpuSharedFence"/> takes it back.
/// </summary>
/// <param name="Value">The fence's state.</param>
internal sealed record SharedFence(GpuSharedFenceState Value) : Handle<GpuSharedFenceState>(Value);
