// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Windows.Browser;

/// <summary>A callback-borrowed Direct3D 11 NT shared texture handle from CEF. Consumers finish native reads before the
/// paint callback returns and never close the handle.</summary>
/// <param name="SharedHandle">The nonzero borrowed texture handle.</param>
[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
internal readonly record struct D3D11SharedTexture(nint SharedHandle)
{
    /// <summary>Gets the nonzero borrowed texture handle.</summary>
    public nint SharedHandle { get; } = SharedHandle != 0 ? SharedHandle : throw new ArgumentException("A shared texture is required.", nameof(SharedHandle));
}
