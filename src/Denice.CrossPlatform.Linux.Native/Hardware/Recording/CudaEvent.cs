// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Linux.Native.Hardware.Recording;

/// <summary>
/// A CUDA event as <see cref="ICudaDriver.CreateEvent"/> hands it out: the <c>CUevent</c>, which its holder passes back to <see cref="ICudaDriver"/> without reading.
/// </summary>
/// <param name="Value">The <c>CUevent</c>.</param>
internal sealed record CudaEvent(nint Value) : Handle<nint>(Value);
