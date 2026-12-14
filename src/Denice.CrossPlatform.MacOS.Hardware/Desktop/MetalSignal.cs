// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.MacOS.Native.Hardware.Desktop;

/// <summary>
/// A GPU signal as <see cref="IMetalWindow.CreateSignal"/> hands it out: its <see cref="MetalSignalState"/>, which its
/// holder passes back to <see cref="IMetalWindow"/> without reading.
/// </summary>
/// <param name="Value">The shared event.</param>
internal sealed record MetalSignal(MetalSignalState Value) : Handle<MetalSignalState>(Value);
