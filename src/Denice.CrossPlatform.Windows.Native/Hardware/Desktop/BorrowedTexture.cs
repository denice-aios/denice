// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Xilium.CefGlue;

namespace Denice.CrossPlatform.Windows.Native.Hardware.Desktop;

/// <summary>
/// One CEF paint callback's Direct3D 11 NT shared texture handle as <see cref="IGpuDevice.BorrowFrame"/> hands it out,
/// made for that callback only: <see cref="IGpuDevice.OpenSharedTexture"/> opens it before the callback returns, and it
/// is never closed.
/// </summary>
/// <param name="Value">The nonzero borrowed NT handle.</param>
internal sealed record BorrowedTexture(nint Value) : Handle<nint>(Value)
{
    /// <summary>Reads the shared texture handle CEF lent one paint callback.</summary>
    /// <param name="info">CEF's borrowed paint information.</param>
    /// <returns>The borrowed texture handle.</returns>
    /// <exception cref="ArgumentException">CEF supplied no texture.</exception>
    internal static BorrowedTexture From(CefAcceleratedPaintInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        return info.SharedTexture != 0 ? new BorrowedTexture(info.SharedTexture) : throw new ArgumentException("A shared texture is required.", nameof(info));
    }
}
