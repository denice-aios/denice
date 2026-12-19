// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.MacOS.Native.Hardware.Desktop;

/// <summary>
/// The owned <see cref="IMetalRendererProbe"/> adapter: the Metal device reads ANGLE's <c>IsMetalRendererAvailable</c>
/// makes, taken through <see cref="MetalWindow"/>, the owner of the Metal library. It makes no native call of its own. It
/// is <c>internal</c>, made only in its assembly's <c>Registration.Register</c> and handed out only as its interface.
/// </summary>
internal sealed class MetalRendererProbe : IMetalRendererProbe
{
    /// <summary>
    /// Initializes a new instance of the <see cref="MetalRendererProbe"/> class. Made only in the assembly's Register
    /// method.
    /// </summary>
    internal MetalRendererProbe()
    {
    }

    /// <inheritdoc />
    public MetalRendererFacts Read() => MetalWindow.ReadRendererFacts();
}
