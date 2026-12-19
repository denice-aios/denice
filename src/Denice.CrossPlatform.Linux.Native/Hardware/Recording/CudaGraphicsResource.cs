// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Linux.Native.Hardware.Recording;

/// <summary>
/// A GL texture registered for CUDA as <see cref="ICudaDriver.RegisterImage"/> hands it out: the <c>CUgraphicsResource</c>, which its holder passes back to <see cref="ICudaDriver"/> without reading.
/// </summary>
/// <param name="Value">The <c>CUgraphicsResource</c>.</param>
internal sealed record CudaGraphicsResource(nint Value) : Handle<nint>(Value);
