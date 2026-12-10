// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using SkiaSharp;

namespace Denice.Desktop.Frames;

/// <summary>
/// What an object is made of, its colour, and how transparent it is. Transparency at any level is a mandate on every object
/// and every material (Tim: "Transparancy levels will not be an option... THEY ARE A MANDATE"): every material is drawn with
/// its opacity, from 0 (not seen) to 1 (fully there), and any level between.
/// </summary>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct ShapeMaterial
{
    /// <summary>The share of its light glass's body shows: the rest is its bright edges.</summary>
    internal const double GlassBody = 0.3;

    /// <summary>The least light a solid surface keeps where it is turned edge-on to the viewer.</summary>
    internal const double SolidShade = 0.45;

    /// <summary>Initializes a new instance of the <see cref="ShapeMaterial"/> struct.</summary>
    /// <param name="kind">What it is made of.</param>
    /// <param name="color">Its colour.</param>
    /// <param name="opacity">How much of it shows: 0 to 1, any level between.</param>
    /// <exception cref="ArgumentOutOfRangeException">The opacity is not 0 to 1.</exception>
    internal ShapeMaterial(ShapeMaterialKind kind, SKColor color, double opacity)
    {
        if (!(opacity >= 0 && opacity <= 1))
        {
            throw new ArgumentOutOfRangeException(nameof(opacity), opacity, "An opacity is 0 to 1.");
        }

        Kind = kind;
        Color = color;
        Opacity = opacity;
    }

    /// <summary>Gets what it is made of.</summary>
    internal ShapeMaterialKind Kind { get; }

    /// <summary>Gets its colour.</summary>
    internal SKColor Color { get; }

    /// <summary>Gets how much of it shows, 0 to 1.</summary>
    internal double Opacity { get; }

    /// <summary>Gets a value indicating whether it adds its light to what is behind it, rather than covering it.</summary>
    internal bool Adds => Kind is ShapeMaterialKind.Glow or ShapeMaterialKind.Wire;

    /// <summary>Gets a value indicating whether its surfaces are drawn: every material but wire.</summary>
    internal bool Fills => Kind != ShapeMaterialKind.Wire;

    /// <summary>Gets a value indicating whether its outlines are drawn as lines of light: wire's, and glass's bright edges.</summary>
    internal bool Outlines => Kind is ShapeMaterialKind.Wire or ShapeMaterialKind.Glass;

    /// <summary>Gets the blend its surfaces are drawn with: added light, or over what is behind.</summary>
    internal SKBlendMode Blend => Adds ? SKBlendMode.Plus : SKBlendMode.SrcOver;

    /// <summary>Gets the same material at another opacity.</summary>
    /// <param name="opacity">The opacity, 0 to 1.</param>
    /// <returns>The material.</returns>
    internal ShapeMaterial WithOpacity(double opacity) => new(Kind, Color, opacity);

    /// <summary>
    /// Gets the light of a surface's alpha: its opacity times the light it is drawn with, and how squarely it faces the
    /// viewer: a solid surface darker turned away, glass's body fainter face-on than edge-on.
    /// </summary>
    /// <param name="light">The light the scene draws it with, 0 to 1.</param>
    /// <param name="facing">How squarely it faces the viewer, 0 (edge-on) to 1 (face-on).</param>
    /// <returns>The alpha's light, 0 to 1.</returns>
    internal double Surface(double light, double facing) => Kind switch
    {
        ShapeMaterialKind.Glow => Opacity * light,
        ShapeMaterialKind.Solid => Opacity * light,
        ShapeMaterialKind.Glass => Opacity * light * GlassBody * (1 - (0.5 * facing)),
        _ => 0,
    };

    /// <summary>Gets the colour of a surface: a solid one shaded by how squarely it faces the viewer; others as they are.</summary>
    /// <param name="facing">How squarely it faces the viewer, 0 to 1.</param>
    /// <returns>The colour, before its alpha.</returns>
    internal SKColor Shade(double facing)
    {
        if (Kind != ShapeMaterialKind.Solid)
        {
            return Color;
        }

        double shade = SolidShade + ((1 - SolidShade) * Math.Clamp(facing, 0, 1));
        return new SKColor((byte)(Color.Red * shade), (byte)(Color.Green * shade), (byte)(Color.Blue * shade));
    }

    /// <summary>Gets the light of an outline's alpha: its opacity times the light it is drawn with.</summary>
    /// <param name="light">The light the scene draws it with, 0 to 1.</param>
    /// <returns>The alpha's light, 0 to 1; none for a material without outlines.</returns>
    internal double Edge(double light) => Outlines ? Opacity * light : 0;
}
