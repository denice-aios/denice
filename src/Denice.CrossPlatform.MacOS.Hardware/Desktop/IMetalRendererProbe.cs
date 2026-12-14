// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.MacOS.Native.Hardware.Desktop;

/// <summary>
/// Reads the Metal device facts Chromium's Metal renderer (ANGLE) checks before it agrees to run on this Mac: whether a
/// Metal device exists, its name, and whether it belongs to the Mac2 GPU family. The decision about those facts belongs to
/// the desktop that holds the interface, so it runs against a fake on any machine.
/// </summary>
public interface IMetalRendererProbe
{
    /// <summary>Reads the system default Metal device's name and family support.</summary>
    /// <returns>The facts.</returns>
    MetalRendererFacts Read();
}
