// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Linux.Native.Hardware.Recording;

/// <summary>A recording's CUDA context as <see cref="ICudaCapture.Open"/> hands it out.</summary>
/// <param name="Value">The context.</param>
internal sealed record CudaRecordingContext(LinuxCudaContext Value) : Handle<LinuxCudaContext>(Value);
