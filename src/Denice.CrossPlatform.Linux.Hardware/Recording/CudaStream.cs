// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Linux.Native.Hardware.Recording;

/// <summary>
/// A CUDA stream as <see cref="ICudaDriver.CreateStream"/> hands it out: the <c>CUstream</c>, which its holder passes back to <see cref="ICudaDriver"/> without reading.
/// </summary>
/// <param name="Value">The <c>CUstream</c>.</param>
internal sealed record CudaStream(nint Value) : Handle<nint>(Value);
