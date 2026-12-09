// Copyright (c) Denice.ai. All rights reserved.

using SkiaSharp;

namespace Denice.Desktop.Frames;

/// <summary>
/// The Degraded colour (decided 2026-12-06: "Full Amber + Brighter"; 2026-12-07: it applies to the whole orb, in ring.html's
/// proportion): about 72 of each 100 of the orb's points and lines turn amber, 25% brighter, as Degraded comes in, and
/// the rest keep their colour. Which ones is fixed by their index, spread through the orb, as ring.html picks its dots.
/// </summary>
internal static class OrbAmber
{
    /// <summary>How much brighter a point or line that turns is once Degraded has come in (ring.html: 25% brighter).</summary>
    internal const double Brighter = 0.25;

    /// <summary>The amber Degraded turns to (ring.html, #f2c66d).</summary>
    internal static readonly SKColor Amber = new(0xf2, 0xc6, 0x6d);

    // ring.html: 72 of each 100, picked by (index * 37) % 100.
    private const int Share = 72;
    private const int Spread = 37;

    /// <summary>Gets a value indicating whether the point or line at an index is one that turns amber.</summary>
    /// <param name="index">Its index among its part's points or lines.</param>
    /// <returns>Whether it turns amber.</returns>
    internal static bool Turns(int index) => (index * Spread) % 100 < Share;

    /// <summary>
    /// Gets the colour of the point or line at an index: its own colour and light, or, for one that turns, blended toward
    /// amber and brightened by how far Degraded has come in.
    /// </summary>
    /// <param name="index">Its index among its part's points or lines.</param>
    /// <param name="colour">Its own colour.</param>
    /// <param name="alpha">Its own light, 0..1.</param>
    /// <param name="amber">How far Degraded has come in, 0..1.</param>
    /// <returns>The colour, its alpha the light.</returns>
    internal static SKColor Of(int index, SKColor colour, double alpha, double amber)
    {
        if (amber <= 0 || !Turns(index))
        {
            return colour.WithAlpha(Alpha(alpha));
        }

        return new SKColor(
            Blend(colour.Red, Amber.Red, amber),
            Blend(colour.Green, Amber.Green, amber),
            Blend(colour.Blue, Amber.Blue, amber),
            Alpha(alpha * (1 + (Brighter * amber))));
    }

    /// <summary>Gets a light, 0..1, as the alpha the orb's points and lines are drawn with.</summary>
    /// <param name="alpha">The light.</param>
    /// <returns>The alpha.</returns>
    internal static byte Alpha(double alpha) => (byte)Math.Round(Math.Clamp(alpha, 0, 1) * 255);

    private static byte Blend(byte from, byte to, double amount) => (byte)(from + ((to - from) * amount));
}
