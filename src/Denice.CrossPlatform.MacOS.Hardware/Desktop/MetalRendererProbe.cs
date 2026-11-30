// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.MacOS.Hardware.Desktop;

/// <summary>
/// The owned <see cref="IMetalRendererProbe"/> adapter: the Metal device reads ANGLE's <c>IsMetalRendererAvailable</c>
/// makes, taken through <see cref="MetalWindow"/>, the owner of the Metal library. It makes no native call of its own. It
/// is <c>internal</c> with a <c>private</c> constructor and handed out only as its interface.
/// </summary>
internal sealed class MetalRendererProbe : IMetalRendererProbe
{
    // Private constructor (Wall 1): only this class's own factory constructs it.
    private MetalRendererProbe()
    {
    }

    /// <inheritdoc />
    public MetalRendererFacts Read() => MetalWindow.ReadRendererFacts();

    /// <summary>Creates the probe.</summary>
    /// <returns>The probe, as its interface.</returns>
    internal static IMetalRendererProbe Create() => new MetalRendererProbe();
}
