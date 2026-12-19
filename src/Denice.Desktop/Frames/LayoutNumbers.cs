// Copyright (c) Denice.ai. All rights reserved.

using System.Text.Json;
using Denice.Desktop.Boot;
using SkiaSharp;

namespace Denice.Desktop.Frames;

/// <summary>
/// The screen's layout numbers the host needs before any page has reported the orb's slot, read from their one file
/// (layout-data.json, which layout.js reads too), and the None layout's orb area and orb slot from them: the rules
/// layout.js's <c>compute</c> and <c>orbIn</c> apply to None without speech, so the orb drawn from the window's first frame
/// sits, and zooms, where the startup page will report it.
/// </summary>
/// <param name="Margin">The window edge, in points.</param>
/// <param name="OrbHeight">The large orb's greatest share of the window height.</param>
internal sealed record LayoutNumbers(double Margin, double OrbHeight)
{
    private static readonly Lazy<LayoutNumbers> Embedded = new(Load);

    /// <summary>Gets the layout numbers embedded in the app.</summary>
    internal static LayoutNumbers Screen => Embedded.Value;

    /// <summary>
    /// Gets the None layout's orb area in a scene, with no speech region: the area inside the margin, which layout.js's
    /// <c>compute</c> gives None as its <c>orbArea</c>.
    /// </summary>
    /// <param name="scene">The scene's size in points, the page's viewport.</param>
    /// <returns>The area, or <see langword="null"/> when the scene has no room inside its margin.</returns>
    internal SKRect? NoneOrbArea(SKSizeI scene)
    {
        double width = scene.Width - (2 * Margin);
        double height = scene.Height - (2 * Margin);
        return width > 0 && height > 0 ? SKRect.Create((float)Margin, (float)Margin, (float)width, (float)height) : null;
    }

    /// <summary>
    /// Gets the None layout's orb slot in a scene, with no speech region: inside the None orb area
    /// (<see cref="NoneOrbArea"/>), the orb as big as fits but at most <see cref="OrbHeight"/> of the height, on the 4-point
    /// grid, centred in the area.
    /// </summary>
    /// <param name="scene">The scene's size in points, the page's viewport.</param>
    /// <returns>The slot, or <see langword="null"/> when the scene has no area for an orb.</returns>
    internal SKRect? NoneOrbSlot(SKSizeI scene)
    {
        if (NoneOrbArea(scene) is not { } area)
        {
            return null;
        }

        double size = Math.Floor(Math.Min(Math.Min(area.Width, area.Height), OrbHeight * scene.Height) / 4) * 4;
        if (!(size > 0))
        {
            return null;
        }

        double x = area.Left + Math.Floor((area.Width - size) / 2);
        double y = area.Top + Math.Floor((area.Height - size) / 2);
        return SKRect.Create((float)x, (float)y, (float)size, (float)size);
    }

    /// <summary>Reads the layout numbers from their embedded file.</summary>
    /// <returns>The numbers.</returns>
    /// <exception cref="InvalidDataException">The file lacks a number the host reads.</exception>
    internal static LayoutNumbers Load()
    {
        using JsonDocument data = BootAssets.ReadJson(BootAssets.LayoutNumbers);
        return new LayoutNumbers(BootAssets.Number(data.RootElement, "margin"), BootAssets.Number(data.RootElement, "orbHeight"));
    }
}
