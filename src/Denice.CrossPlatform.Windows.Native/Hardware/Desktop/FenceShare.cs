// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Windows.Native.Hardware.Desktop;

/// <summary>
/// An NT handle another device opens a shared fence through, as callers hold it:
/// <see cref="IGpuSharedFence.CreateSharedHandle"/> makes it, <see cref="IGpuDevice.OpenSharedFence"/> opens it and
/// <see cref="IGpuSharedFence.CloseSharedHandle"/> closes it.
/// </summary>
/// <param name="Value">The NT handle.</param>
internal sealed record FenceShare(nint Value) : Handle<nint>(Value);
