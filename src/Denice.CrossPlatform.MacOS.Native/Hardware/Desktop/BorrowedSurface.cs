// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Xilium.CefGlue;

namespace Denice.CrossPlatform.MacOS.Native.Hardware.Desktop;

/// <summary>
/// One CEF paint callback's IOSurface as <see cref="IMetalWindow.BorrowFrame"/> hands it out, made for that callback
/// only: <see cref="IMetalWindow.CopyToPicture"/> reads it before the callback returns and never releases it.
/// </summary>
/// <param name="Value">The nonzero borrowed <c>IOSurfaceRef</c>.</param>
internal sealed record BorrowedSurface(nint Value) : Handle<nint>(Value)
{
    /// <summary>Reads the IOSurface CEF lent one paint callback.</summary>
    /// <param name="info">CEF's borrowed paint information.</param>
    /// <returns>The borrowed surface.</returns>
    /// <exception cref="ArgumentException">CEF supplied no surface.</exception>
    internal static BorrowedSurface From(CefAcceleratedPaintInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        return info.SharedTexture != 0 ? new BorrowedSurface(info.SharedTexture) : throw new ArgumentException("A shared texture is required.", nameof(info));
    }
}
