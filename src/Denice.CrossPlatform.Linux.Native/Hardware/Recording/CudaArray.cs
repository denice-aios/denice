// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Linux.Native.Hardware.Recording;

/// <summary>
/// A mapped resource's array as <see cref="ICudaDriver.MappedArray"/> hands it out: the <c>CUarray</c>, which its holder passes back to <see cref="ICudaDriver"/> without reading.
/// </summary>
/// <param name="Value">The <c>CUarray</c>.</param>
internal sealed record CudaArray(nint Value) : Handle<nint>(Value);
