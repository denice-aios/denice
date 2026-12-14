// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Windows.Native.Hardware.Desktop;

/// <summary>
/// One enumeration of the system's DXGI adapters as callers hold it: its <see cref="GraphicsAdaptersState"/>, which only
/// this assembly reads. <see cref="IGraphicsAdapters.Open"/> makes it and <see cref="IGraphicsAdapters.Close"/> releases it.
/// </summary>
/// <param name="Value">The enumeration's state.</param>
internal sealed record AdapterEnumeration(GraphicsAdaptersState Value) : Handle<GraphicsAdaptersState>(Value);
