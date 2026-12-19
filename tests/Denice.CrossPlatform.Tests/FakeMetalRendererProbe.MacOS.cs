// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.MacOS.Native.Hardware.Desktop;

namespace Denice.CrossPlatform.Tests;

/// <summary>A Metal renderer probe with no hardware: it returns the facts the test sets and counts the reads.</summary>
internal sealed class FakeMetalRendererProbe : IMetalRendererProbe
{
    internal MetalRendererFacts Facts { get; set; } = new("Apple M1", true, true);

    internal int Reads { get; private set; }

    /// <inheritdoc />
    public MetalRendererFacts Read()
    {
        Reads++;
        return Facts;
    }
}
