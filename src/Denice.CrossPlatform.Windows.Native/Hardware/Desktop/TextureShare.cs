// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Windows.Native.Hardware.Desktop;

/// <summary>
/// An NT handle another device opens a shared texture through, as callers hold it:
/// <see cref="IGpuTexture.CreateSharedHandle"/> makes it, <see cref="IGpuDevice.OpenSharedTexture(Handle, Handle)"/> opens
/// it and <see cref="IGpuTexture.CloseSharedHandle"/> closes it.
/// </summary>
/// <param name="Value">The NT handle.</param>
internal sealed record TextureShare(nint Value) : Handle<nint>(Value);
