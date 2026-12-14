// Copyright (c) Denice.ai. All rights reserved.

using Vortice.DXGI;

namespace Denice.CrossPlatform.Windows.Native.Hardware.Desktop;

/// <summary>
/// The state of one enumeration of the system's adapters (the plain half of <see cref="IGraphicsAdapters"/>): the DXGI
/// factory it enumerates through. The holder keeps it while it chooses an adapter and gives it back to
/// <see cref="IGraphicsAdapters.Close"/>; only the adapters behaviour reads it.
/// </summary>
internal sealed class GraphicsAdaptersState
{
    /// <summary>Initializes a new instance of the <see cref="GraphicsAdaptersState"/> class.</summary>
    /// <param name="factory">The DXGI factory, released by <see cref="IGraphicsAdapters.Close"/>.</param>
    internal GraphicsAdaptersState(IDXGIFactory1 factory)
    {
        Factory = factory;
    }

    /// <summary>Gets the DXGI factory, released by <see cref="IGraphicsAdapters.Close"/>.</summary>
    internal IDXGIFactory1 Factory { get; }
}
