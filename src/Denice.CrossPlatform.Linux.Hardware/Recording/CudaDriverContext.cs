// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Linux.Native.Hardware.Recording;

/// <summary>
/// A CUDA driver context as <see cref="ICudaDriver.Pop"/> and <see cref="ICudaDriver.Handle"/> hand it out: the <c>CUcontext</c>, which its holder only compares. Two for the same pointer are equal, so a popped context is matched to the expected one.
/// </summary>
/// <param name="Value">The <c>CUcontext</c>.</param>
internal sealed record CudaDriverContext(nint Value) : Handle<nint>(Value);
