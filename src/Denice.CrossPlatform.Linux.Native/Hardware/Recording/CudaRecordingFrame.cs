// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Linux.Native.Hardware.Recording;

/// <summary>A pooled device frame as <see cref="ICudaCapture.CopyTexture"/> hands it out: one per pooled frame, made once.</summary>
/// <param name="Value">The frame.</param>
internal sealed record CudaRecordingFrame(LinuxCudaContext.DeviceFrame Value) : Handle<LinuxCudaContext.DeviceFrame>(Value);
