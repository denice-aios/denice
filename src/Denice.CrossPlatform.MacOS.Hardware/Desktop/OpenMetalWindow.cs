// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.MacOS.Native.Hardware.Desktop;

/// <summary>
/// An open GPU window as <see cref="IMetalWindow.Open"/> hands it out: its <see cref="MetalWindowState"/>, which the
/// desktop window keeps and passes back to <see cref="IMetalWindow"/> on every call without reading.
/// </summary>
/// <param name="Value">The window's native objects.</param>
internal sealed record OpenMetalWindow(MetalWindowState Value) : Handle<MetalWindowState>(Value);
