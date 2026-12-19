// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.Desktop.Frames;

/// <summary>
/// How Degraded shows in one frame (ring.html, decided 2026-12-06 and 2026-12-07): how far the orb's amber share has turned
/// amber and brighter, and, while Degraded shows, which time it went in and how long ago, which the shoves are counted
/// from. Normal is <see langword="default"/>: no amber and no shoves.
/// </summary>
/// <param name="Amber">How far the amber share has turned, 0..1: eased in as it goes in, out as it comes out.</param>
/// <param name="Episode">Which time Degraded went in, counted from 1, or 0 for normal; each time is torn its own way.</param>
/// <param name="Seconds">The seconds since Degraded went in.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct OrbDegradedLook(double Amber, long Episode, double Seconds)
{
    /// <summary>Gets the normal orb: no amber, no shoves.</summary>
    internal static OrbDegradedLook Normal => default;

    /// <summary>Gets a value indicating whether the orb is torn by shoves.</summary>
    internal bool Jerking => Episode > 0;
}
