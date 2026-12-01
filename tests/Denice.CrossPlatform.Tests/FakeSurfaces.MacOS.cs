// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Tests;

/// <summary>The fake IOSurface identities the tests hand to the GPU window.</summary>
internal static class FakeSurfaces
{
    /// <summary>A page IOSurface.</summary>
    internal const nint Page = 0x1000;

    /// <summary>A popup IOSurface.</summary>
    internal const nint Popup = 0x2000;
}
