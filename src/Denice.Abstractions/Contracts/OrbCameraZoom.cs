// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;

namespace Denice.Abstractions.Contracts;

/// <summary>
/// A zoom asked of one of the orb's cameras (<see cref="IOrbCameras"/>): a share of the original size, 1 for 100% (today's
/// size, 1:1) and 2 for 200% (2:1), reached over a time.
/// </summary>
/// <param name="Camera">The camera's name.</param>
/// <param name="Zoom">The zoom, as a share of the original size; greater than 0.</param>
/// <param name="Over">How long the change takes; zero for at once.</param>
public sealed record OrbCameraZoom(string Camera, double Zoom, TimeSpan Over)
{
    /// <summary>Reads a zoom as a script and a setting write it: a percentage greater than 0, such as <c>200%</c>.</summary>
    /// <param name="percent">The text.</param>
    /// <returns>The zoom as a share of the original size, 2 for <c>200%</c>; <see langword="null"/> when the text is not one.</returns>
    public static double? Share(string percent) =>
        percent is [.. var number, '%']
            && decimal.TryParse(number, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal value) && value > 0
                ? (double)(value / 100)
                : null;

    /// <summary>Writes a zoom as a percentage: <c>200%</c> for 2.</summary>
    /// <param name="share">The zoom, as a share of the original size.</param>
    /// <returns>The percentage.</returns>
    public static string Percent(double share) => (share * 100).ToString("0.##", CultureInfo.InvariantCulture) + "%";
}
