// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.MacOS.Native.Hardware.Desktop;

/// <summary>
/// A window's import side as <see cref="IMetalWindow.OpenImport"/> hands it out: its <see cref="MetalImportState"/>,
/// which the importing thread passes back to <see cref="IMetalWindow"/> without reading.
/// </summary>
/// <param name="Value">The import queue and its Skia context.</param>
internal sealed record MetalImport(MetalImportState Value) : Handle<MetalImportState>(Value);
